using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static GI_Subtitles.Core.Storage.StoragePaths;

namespace GI_Subtitles.Core.Storage
{
    // The UI persists the request only. Copying and switching paths run on
    // the next startup, before any matcher, download or OCR worker exists.
    internal sealed class GameDataStorage
    {
        internal static readonly GameDataStorage Current = new GameDataStorage(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GI-Subtitles"));

        internal static GameDataStorage ForRoot(string root) =>
            Equal(Path.GetFullPath(root).TrimEnd('\\'), Current._root) ? Current : new GameDataStorage(root);

        private readonly string _root;
        private readonly string _file;
        // Usage holds directory handles without delete sharing. Preflight requests
        // DELETE access, so wait for the scan before taking the UI's state lock.
        private readonly object _scanGate = new object();
        private readonly object _gate = new object();
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        internal GameDataStorage(string dataRoot)
        {
            // Default AppData may be redirected to a UNC share. Only opt-in
            // relocation requires local NTFS storage and junction support.
            _root = Path.GetFullPath(dataRoot).TrimEnd('\\');
            _file = Path.Combine(_root, ".game-storage.json");
        }

        private GameStorageState Read() => GameStorageState.Load(_file);
        private string Folder(StorageRoot root) => root.Local ? _root : root.Path;
        private string Alias(string game) => Path.Combine(_root, game);
        internal string DefaultLocation => _root;
        internal string Location => Folder(Read().Active);
        internal bool IsDefault => Read().Active.Local;
        internal bool HasPending => Read().Pending != null;
        internal bool CanCancel => Read().Pending is { Kind: MoveKind.Move, Phase: MovePhase.Copy };
        internal bool CanReconnect => MissingRoots(Read()).Any();

        private bool RootAvailable(StorageRoot root)
        {
            try { RequireRoot(root); return true; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        private IEnumerable<StorageRoot> MissingRoots(GameStorageState state)
        {
            // Relink only needs the *new* path. Add shares one root with Active.
            var pending = state.Pending;
            if (pending?.Kind != MoveKind.Relink && !RootAvailable(state.Active))
                yield return state.Active;
            if (pending != null && pending.Kind != MoveKind.Add && !RootAvailable(pending.Destination))
                yield return pending.Destination;
        }
        internal string PendingLocation => Folder(Read().Pending.Destination);

        // Test hook at scan and transaction boundaries. No production
        // callback is installed and recovery never depends on this delegate.
        internal Action<string> Checkpoint { get; set; }

        private void RequireRoot(StorageRoot root)
        {
            if (root.Local) return;
            RequireSeparate(_root, root.Path);
            Physical(root.Path);
            if (!Directory.Exists(root.Marker))
                throw new IOException($"Game data drive missing or changed: {root.Path}");
            Physical(root.Marker);
        }

        private void CheckMapping(StorageRoot active, string game, bool repair)
        {
            string alias = Alias(game);
            string expected = Path.Combine(active.Path, game);
            Physical(expected);
            string target = DirectoryJunction.ReadTarget(alias);
            if (Equal(target, expected)) return;
            if (repair && target == null && !Directory.Exists(alias))
            {
                DirectoryJunction.Create(alias, expected);
                return;
            }
            throw new IOException($"Unexpected game directory: {alias}. Expected a junction to {expected}.");
        }

        private void CheckActive(GameStorageState state, bool repair)
        {
            if (state.Pending != null)
                throw new IOException("Game data migration pending. Restart the application to continue.");
            RequireRoot(state.Active);
            foreach (string game in state.Active.Games) CheckMapping(state.Active, game, repair);
        }

        internal void Validate()
        {
            lock (_gate) CheckActive(Read(), true);
        }

        // Readers must not create a replacement folder if a drive goes away.
        internal void ValidateGame(string game) => ResolveGameDirectory(game);

        // Show and open the physical folder from the same snapshot as the mapping check.
        // Downloads and matchers still use the stable AppData junction.
        internal string ResolveGameDirectory(string game)
        {
            lock (_gate)
            {
                var state = Read();
                if (state.Pending != null) throw new IOException("Restart to finish moving game data.");
                if (state.Active.Local)
                {
                    CheckNames(new[] { game });
                    return Alias(game);
                }
                RequireRoot(state.Active);
                if (!state.Active.Games.Contains(game, Names))
                    throw new IOException($"Game is not registered in {state.Active.Path}: {game}");
                CheckMapping(state.Active, game, false);
                return Path.Combine(state.Active.Path, game);
            }
        }

        internal IDisposable HoldForDownload(string game)
        {
            lock (_gate)
            {
                var state = Read();
                if (state.Active.Local && state.Pending == null) return null;
                ValidateGame(game);
                return DirectoryJunction.HoldDirectory(Path.Combine(state.Active.Path, game));
            }
        }

        // Prepare newly registered custom games as well as built-ins. If a
        // manually installed game already has local files, it follows the same
        // verified migration as existing games. Never silently adopt a collision.
        internal bool PrepareNewGames(string[] games) => RegisterGames(games, resumeImmediately: false);

        private bool RegisterGames(string[] games, bool resumeImmediately)
        {
            lock (_scanGate)
            lock (_gate)
            {
                var state = Read();
                CheckActive(state, true);
                if (state.Active.Local) return false;
                var additions = games.Except(state.Active.Games, Names).ToArray();
                if (additions.Length == 0) return false;
                CheckNames(additions);
                var destination = new StorageRoot
                {
                    Path = state.Active.Path, Id = state.Active.Id,
                    Games = state.Active.Games.Concat(additions).ToArray()
                };
                foreach (string name in additions)
                    RequireUnused(Path.Combine(destination.Path, name));
                state.Pending = Plan(additions, destination, MoveKind.Add, _root);
                state.Save(_file);
                if (resumeImmediately) Resume(null);
                return true;
            }
        }

        internal void EnsureGame(string game)
        {
            CheckNames(new[] { game });
            lock (_gate)
            {
                var state = Read();
                if (state.Pending != null) throw new IOException("Restart to finish moving game data.");
                if (state.Active.Local)
                {
                    Directory.CreateDirectory(Alias(game));
                    return;
                }
                RequireRoot(state.Active);
                if (state.Active.Games.Contains(game, Names))
                {
                    CheckMapping(state.Active, game, true);
                    return;
                }
            }

            // Only a new game needs preflight. Drop _gate before waiting for
            // _scanGate; RegisterGames rechecks the active storage state under both.
            RegisterGames(new[] { game }, resumeImmediately: true);
        }

        // The language-pack page only needs logical file sizes. Do not repair
        // mappings, create folders or require migration's delete access here.
        internal GameStorageUsage ReadUsage(string[] games)
        {
            lock (_scanGate) return MeasureUsage(games);
        }

        private GameStorageUsage MeasureUsage(string[] games)
        {
            StorageRoot Snapshot()
            {
                lock (_gate)
                {
                    var state = Read();
                    CheckActive(state, repair: false);
                    return state.Active;
                }
            }

            // Keep a large voice library scan off the lock used by the UI for
            // switching games. Validate again before publishing the measurements.
            Physical(_root);
            using var local = DirectoryJunction.HoldDirectory(_root);
            var active = Snapshot();
            using var external = active.Local ? null : DirectoryJunction.HoldDirectory(active.Path);

            // The stored list can contain delisted games. Newly catalogued
            // games may still have a local folder awaiting registration.
            var names = active.Games.Concat(games).Distinct(Names).ToArray();
            CheckNames(names);
            var managed = new HashSet<string>(active.Games, Names);
            var sizes = new Dictionary<string, long>(Names);
            foreach (string game in names)
            {
                bool moved = managed.Contains(game);
                string path = moved ? Path.Combine(active.Path, game) : Alias(game);
                if (!moved)
                {
                    // Only an absent, unregistered game is a legitimate zero.
                    // Directory.Exists would also hide access and I/O errors.
                    try { File.GetAttributes(path); }
                    catch (FileNotFoundException)
                    {
                        sizes.Add(game, 0);
                        continue;
                    }
                }
                sizes.Add(game, DirectoryBytes(new DirectoryInfo(path)));
            }
            var current = Snapshot();
            if (active.Id != current.Id || !Equal(active.Path, current.Path) ||
                !active.Games.SequenceEqual(current.Games, Names))
                throw new IOException("The game data location changed during the scan. Refresh to measure it again.");
            return new GameStorageUsage(sizes, new DriveInfo("C").AvailableFreeSpace, Folder(active), active.Local);
        }

        private long DirectoryBytes(DirectoryInfo folder)
        {
            // Open each directory without following reparse points and keep
            // its parent in place while descending. File lengths come from
            // the directory listing even when the files are open exclusively.
            using var guard = DirectoryJunction.HoldDirectory(folder.FullName);
            Checkpoint?.Invoke("usage-directory:" + folder.Name);
            long bytes = 0;
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Cannot measure a linked game data entry: {entry.FullName}");
                bytes = checked(bytes + (entry is DirectoryInfo child ? DirectoryBytes(child) : ((FileInfo)entry).Length));
            }
            return bytes;
        }

        internal StorageReport Inspect(string[] games, string destination)
        {
            lock (_scanGate)
            lock (_gate)
            {
                var state = Read();
                CheckActive(state, false);
                return Describe(state.Active, games, destination, out _);
            }
        }

        internal void Schedule(string[] games, string destination)
        {
            lock (_scanGate)
            lock (_gate)
            {
                var state = Read();
                CheckActive(state, false);
                Describe(state.Active, games, destination, out StorageMove move);
                if (move == null) throw new IOException("The selected location is already in use.");
                var target = move.Destination;
                if (!target.Local)
                {
                    ProbeDestination(target.Path);
                    Physical(target.Path);
                    if (Directory.EnumerateFileSystemEntries(target.Path).Any())
                        throw new IOException($"Storage folder is no longer empty: {target.Path}");
                    Directory.CreateDirectory(target.Marker);
                }
                state.Pending = move;
                try
                {
                    RequireRoot(target);
                    state.Save(_file);
                }
                catch
                {
                    if (!target.Local) GameStorageState.RemoveMarker(target.Marker);
                    throw;
                }
            }
        }

        private StorageReport Describe(StorageRoot active, string[] games, string destination, out StorageMove move)
        {
            Normalize(_root);
            string from = Folder(active);
            string to = destination == null ? _root : Normalize(destination);
            bool changing = !Equal(from, to);
            var names = active.Local ? games.Distinct(Names).ToArray() : active.Games;
            CheckNames(names);
            if (changing)
            {
                if (!Equal(to, _root))
                {
                    RequireSeparate(_root, to);
                    RequireSeparate(from, to);
                    Physical(to, allowMissing: true);
                    string occupied = Directory.Exists(to) ? Directory.EnumerateFileSystemEntries(to).FirstOrDefault() : null;
                    if (occupied != null)
                        throw new IOException($"Folder contains {occupied}. Select another empty game data folder.");
                }
                CheckDrive(to);
                CheckDrive(_root);
                Physical(_root);
            }
            var next = Equal(to, _root) ? new StorageRoot() :
                new StorageRoot { Id = Guid.NewGuid(), Path = to, Games = names };
            var candidate = Plan(names, next, MoveKind.Move, from);
            if (changing) CheckSpace(to, candidate.Bytes);
            move = changing ? candidate : null;
            var drive = new DriveInfo(Path.GetPathRoot(to));
            return new StorageReport
            {
                Location = to, Bytes = candidate.Bytes, AvailableBytes = drive.AvailableFreeSpace,
                GameCount = names.Length - candidate.Empty.Length
            };
        }

        private static StorageMove Plan(string[] names, StorageRoot target, MoveKind kind, string from)
        {
            var missing = new List<string>();
            long size = 0;
            foreach (string game in names)
            {
                string path = Path.Combine(from, game);
                if (DirectoryJunction.ReadTarget(path) != null)
                    throw new IOException($"Cannot move a manually linked folder: {path}");
                if (!Directory.Exists(path)) missing.Add(game);
                else size = checked(size + StorageTree.Measure(path));
            }
            if (kind == MoveKind.Add)
                CheckSpace(target.Path, size);
            return new StorageMove
            {
                Destination = target, Games = names, Kind = kind, Empty = missing.ToArray(), Bytes = size
            };
        }

        private void ProbeDestination(string destination)
        {
            Directory.CreateDirectory(destination);
            string probe = ".probe-" + Guid.NewGuid().ToString("N");
            string target = Path.Combine(destination, probe);
            string alias = Alias(probe);
            Directory.CreateDirectory(target);
            try
            {
                DirectoryJunction.Create(alias, target);
                DirectoryJunction.Remove(alias, target);
            }
            finally { Directory.Delete(target, recursive: false); }
        }

        private static void CheckDrive(string path)
        {
            var drive = new DriveInfo(Path.GetPathRoot(path));
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed || !Equal(drive.DriveFormat, "NTFS"))
                throw new IOException($"Select a local NTFS fixed drive: {path}");
        }

        private static void CheckSpace(string path, long size)
        {
            var drive = new DriveInfo(Path.GetPathRoot(path));
            // Leave space for publishing the journal even when returning home.
            const long reserve = 1024 * 1024;
            if (drive.AvailableFreeSpace - reserve < size)
                throw new IOException($"Insufficient space on {drive.Name}. Required: {size + reserve:N0} bytes.");
        }

        private static void RequireUnused(string path)
        {
            if (DirectoryJunction.ReadTarget(path) != null || Directory.Exists(path))
                throw new IOException($"Directory already in use: {path}");
        }

        internal void Reconnect(string root)
        {
            lock (_gate)
            {
                var state = Read();
                string path = Normalize(root);
                var missing = MissingRoots(state).FirstOrDefault(r =>
                    Directory.Exists(Path.Combine(path, Path.GetFileName(r.Marker))));
                if (missing == null) throw new IOException($"No matching game data marker in {path}.");
                var target = new StorageRoot { Id = missing.Id, Path = path, Games = missing.Games };
                CheckDrive(target.Path);
                RequireRoot(target);
                if (state.Pending != null)
                {
                    ReconnectPending(state, missing, target);
                    return;
                }
                foreach (string game in target.Games)
                {
                    Physical(Path.Combine(target.Path, game));
                    string alias = Alias(game);
                    string current = DirectoryJunction.ReadTarget(alias);
                    if (current == null ? Directory.Exists(alias) : !Equal(current, Path.Combine(state.Active.Path, game)))
                        throw new IOException($"Unexpected game directory: {alias}");
                }
                state.Pending = new StorageMove
                {
                    Kind = MoveKind.Relink, Phase = MovePhase.Switch, Games = target.Games, Destination = target
                };
                state.Save(_file);
            }
        }

        private void ReconnectPending(GameStorageState state, StorageRoot missing, StorageRoot target)
        {
            var move = state.Pending;
            bool source = missing == state.Active;
            var other = source ? move.Destination : state.Active;
            StorageRoot swapped = null;
            if (!other.Local && move.Kind == MoveKind.Move)
            {
                if (Equal(other.Path, target.Path))
                {
                    // Both letters changed places. Neither path can be
                    // published on its own. Require both original markers.
                    swapped = new StorageRoot { Path = missing.Path, Games = other.Games, Id = other.Id };
                    CheckDrive(swapped.Path);
                    RequireRoot(swapped);
                    RequireSeparate(swapped.Path, target.Path);
                }
                else RequireSeparate(other.Path, target.Path);
            }
            // Detach only junctions still pointing at the lost location. If
            // interrupted before Save the old journal still asks for the same
            // marker. After Save each phase can recreate missing junctions.
            using var guard = DirectoryJunction.HoldDirectory(target.Marker);
            using var secondGuard = swapped == null ? null : DirectoryJunction.HoldDirectory(swapped.Marker);
            DetachMissing(missing, target, move.Kind == MoveKind.Add ? move.Destination.Games : missing.Games);
            if (swapped != null)
            {
                DetachMissing(other, swapped, other.Games);
                other.Path = swapped.Path;
            }
            missing.Path = target.Path;
            if (move.Kind == MoveKind.Add) move.Destination.Path = target.Path;
            state.Save(_file);
        }

        private void DetachMissing(StorageRoot missing, StorageRoot target, string[] games)
        {
            foreach (string game in games)
            {
                string alias = Alias(game);
                string old = Path.Combine(missing.Path, game);
                if (Equal(DirectoryJunction.ReadTarget(alias), old))
                {
                    Physical(Path.Combine(target.Path, game));
                    DirectoryJunction.Remove(alias, old);
                }
            }
        }

        // Before the first switch the original paths are untouched. Keep any
        // partial copies for inspection rather than deleting unverified files.
        internal void CancelBeforeSwitch()
        {
            lock (_gate)
            {
                var state = Read();
                if (state.Pending?.Phase != MovePhase.Copy || state.Pending.Kind != MoveKind.Move)
                    throw new InvalidOperationException();
                var destination = state.Pending.Destination;
                state.Pending = null;
                state.Save(_file);
                if (!destination.Local) GameStorageState.RemoveMarker(destination.Marker);
            }
        }

        internal void Resume(IProgress<StorageProgress> progress)
        {
            lock (_gate)
            {
                var state = Read();
                var plan = state.Pending;
                if (plan == null) return;
                Physical(_root);
                CheckDrive(_root);
                GameStorageState.RequireJournal(_file);
                var from = plan.Kind == MoveKind.Add ? new StorageRoot() : state.Active;
                var to = plan.Destination;
                if (plan.Kind != MoveKind.Relink) RequireRoot(state.Active);
                if (!to.Local)
                {
                    CheckDrive(to.Path);
                    RequireSeparate(_root, to.Path);
                    if (plan.Kind == MoveKind.Move)
                    {
                        RequireSeparate(Folder(from), to.Path);
                    }
                    RequireRoot(to);
                }

                string Stage(int index) => Path.Combine(Folder(to), $".copy-{plan.Id:N}-{index}");
                string Backup(int index) => Path.Combine(_root, $".old-{plan.Id:N}-{index}");
                string Source(int index) => Path.Combine(Folder(from), plan.Games[index]);
                string Final(int index) => Path.Combine(Folder(to), plan.Games[index]);
                bool Empty(int index) => plan.Empty.Contains(plan.Games[index], Names);
                long completed = 0;
                void Report(int i, long delta)
                {
                    completed += delta;
                    progress?.Report(new StorageProgress
                    {
                        Game = plan.Games[i], CompletedBytes = completed, TotalBytes = plan.Bytes
                    });
                }

                if (plan.Phase == MovePhase.Copy)
                {
                    if (!to.Local && plan.Kind == MoveKind.Move)
                    {
                        var expected = new HashSet<string>(Enumerable.Range(0, plan.Games.Length).Select(Stage), Names);
                        expected.Add(to.Marker);
                        foreach (string entry in Directory.EnumerateFileSystemEntries(to.Path))
                            if (!expected.Contains(entry))
                                throw new IOException($"Unexpected entry in storage folder: {entry}");
                    }
                    for (int i = 0; i < plan.Games.Length; i++)
                    {
                        Report(i, 0);
                        RequireRoot(from);
                        RequireRoot(to);
                        if (!to.Local) RequireUnused(Final(i));
                        if (Empty(i))
                        {
                            RequireUnused(Source(i));
                            Physical(Stage(i), allowMissing: true);
                            Directory.CreateDirectory(Stage(i));
                            if (Directory.EnumerateFileSystemEntries(Stage(i)).Any())
                                throw new IOException($"Unexpected files: {Stage(i)}");
                        }
                        else
                        {
                            if (!from.Local) CheckMapping(from, plan.Games[i], true);
                            StorageTree.CopyAndVerify(Source(i), Stage(i), bytes => Report(i, bytes), resume: true);
                        }
                    }
                    RequireRoot(from);
                    RequireRoot(to);
                    plan.Phase = MovePhase.Switch;
                    state.Save(_file);
                    Checkpoint?.Invoke("copied");
                }

                completed = plan.Bytes;
                if (plan.Phase == MovePhase.Switch)
                {
                    for (int i = 0; i < plan.Games.Length; i++)
                    {
                        Report(i, 0);
                        if (plan.Kind != MoveKind.Relink) RequireRoot(from);
                        RequireRoot(to);
                        string game = plan.Games[i];
                        string alias = Alias(game);
                        string link = DirectoryJunction.ReadTarget(alias);
                        if (plan.Kind != MoveKind.Relink)
                        {
                            // Recheck a resumed copy before publishing, including
                            // the gap between saving the journal and moving a folder.
                            string old = from.Local && Directory.Exists(Backup(i)) ? Backup(i) : Source(i);
                            bool staged = Directory.Exists(Stage(i));
                            if (staged && !to.Local) RequireUnused(Final(i));
                            string copy = staged ? Stage(i) : Final(i);
                            if (!Empty(i)) StorageTree.Verify(old, copy);
                            else
                            {
                                Physical(copy);
                                if (Directory.EnumerateFileSystemEntries(copy).Any())
                                    throw new IOException($"Unexpected files: {copy}");
                            }

                            if (from.Local && !Empty(i) && !Directory.Exists(Backup(i)))
                            {
                                Directory.Move(alias, Backup(i));
                                Checkpoint?.Invoke("backup");
                            }
                        }
                        if (link != null && !Equal(link, Final(i)))
                        {
                            if (from.Local) throw new IOException($"Unmanaged junction: {alias}");
                            DirectoryJunction.Remove(alias, Source(i));
                            Checkpoint?.Invoke("unlinked");
                        }
                        if (plan.Kind != MoveKind.Relink && Directory.Exists(Stage(i)))
                        {
                            RequireUnused(Final(i));
                            Directory.Move(Stage(i), Final(i));
                            Checkpoint?.Invoke("published");
                        }
                        Physical(Final(i));
                        if (!to.Local && DirectoryJunction.ReadTarget(alias) == null)
                            DirectoryJunction.Create(alias, Final(i));
                        Checkpoint?.Invoke("linked");
                    }
                    if (plan.Kind != MoveKind.Relink)
                    {
                        plan.Phase = MovePhase.Clean;
                        state.Save(_file);
                        Checkpoint?.Invoke("committed");
                    }
                }

                // The new tree is complete. Cleanup is idempotent and compares
                // each surviving source file against the live copy before unlink.
                RequireRoot(to);
                foreach (string game in to.Games) CheckMapping(to, game, true);
                if (plan.Phase == MovePhase.Clean)
                {
                    for (int i = 0; i < plan.Games.Length; i++)
                    {
                        Report(i, 0);
                        RequireRoot(from);
                        RequireRoot(to);
                        Physical(Final(i));
                        string obsolete = from.Local ? Backup(i) : Source(i);
                        if (!Empty(i) && Directory.Exists(obsolete))
                            StorageTree.DeleteVerified(obsolete, Final(i));
                        Checkpoint?.Invoke("cleaned");
                    }
                }
                RequireRoot(to);
                state.Active = to;
                state.Pending = null;
                state.Save(_file);
                if (plan.Kind == MoveKind.Move && !from.Local)
                    GameStorageState.RemoveMarker(from.Marker);
            }
        }
    }
}
