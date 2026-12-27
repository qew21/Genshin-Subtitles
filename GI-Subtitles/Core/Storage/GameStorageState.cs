using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using GI_Subtitles.Common;

namespace GI_Subtitles.Core.Storage
{
    internal sealed class GameStorageUsage
    {
        public IReadOnlyDictionary<string, long> BytesByGame { get; }
        public long TotalBytes { get; }
        public long FreeBytesOnC { get; }
        public string Location { get; }
        public bool IsDefault { get; }

        internal GameStorageUsage(Dictionary<string, long> sizes, long freeBytesOnC, string location, bool isDefault)
        {
            BytesByGame = new ReadOnlyDictionary<string, long>(sizes);
            TotalBytes = sizes.Values.Sum();
            FreeBytesOnC = freeBytesOnC;
            Location = location;
            IsDefault = isDefault;
        }
    }

    internal sealed class StorageReport
    {
        public string Location { get; set; }
        public long Bytes { get; set; }
        public long AvailableBytes { get; set; }
        public int GameCount { get; set; }
    }

    internal sealed class StorageProgress
    {
        public string Game { get; set; }
        public long CompletedBytes { get; set; }
        public long TotalBytes { get; set; }
    }

    // A single replace publishes both the chosen root and the recovery state.
    // This file never lives on the drive whose availability it describes.
    [JsonObject(ItemRequired = Required.Always)]
    internal sealed class GameStorageState
    {
        public int Version { get; set; } = 1;
        public StorageRoot Active { get; set; } = new StorageRoot();
        [JsonProperty(Required = Required.AllowNull)]
        public StorageMove Pending { get; set; }

        public static GameStorageState Load(string path)
        {
            try
            {
                var state = JsonConvert.DeserializeObject<GameStorageState>(File.ReadAllText(path));
                if (state == null || state.Version != 1) throw new InvalidDataException(path);
                state.Active.Validate();
                state.Pending?.Validate(state.Active);
                return state;
            }
            catch (FileNotFoundException)
            {
                // Distinguish a first run from a lost journal, especially
                // while a game is temporarily under its backup name.
                if (Directory.Exists(path + ".active"))
                    throw new InvalidDataException($"Missing storage settings. Restore {path} before continuing.");
                return new GameStorageState();
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"Invalid storage settings. Restore or repair {path}.", e);
            }
        }

        public void Save(string path)
        {
            Active.Validate();
            Pending?.Validate(Active);
            bool guarded = Pending != null || !Active.Local;
            bool exists = File.Exists(path);
            if (guarded)
            {
                // A crash during the first reservation must leave either a
                // genuine first run or a readable, idle local record. Never
                // publish a pending job and then fail to create its guard.
                if (!exists)
                {
                    if (!Active.Local || Pending?.Phase != MovePhase.Copy || Directory.Exists(path + ".active"))
                        throw new IOException($"Missing storage journal: {path}");
                    new GameStorageState().Publish(path, replace: false);
                    exists = true;
                }
                RequireJournal(path);
            }
            Publish(path, exists);
            if (!guarded) RemoveMarker(path + ".active");
        }

        private void Publish(string path, bool replace)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            byte[] data = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(this, Formatting.Indented));
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
                if (replace) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch
            {
                try { File.Delete(temp); }
                catch (Exception ex) { Logger.Log.Warn($"Cannot remove uncommitted journal {temp}", ex); }
                throw;
            }
        }

        internal static void RequireJournal(string path)
        {
            Directory.CreateDirectory(path + ".active");
            StoragePaths.Physical(path + ".active");
        }

        internal static void RemoveMarker(string marker)
        {
            // The commit point is the journal replacement. Never report a
            // committed operation as failed because an empty marker was locked.
            try
            {
                if (!Directory.Exists(marker)) return;
                StoragePaths.Physical(marker);
                Directory.Delete(marker, recursive: false);
            }
            catch (Exception ex) { Logger.Log.Warn($"Could not remove obsolete storage marker {marker}", ex); }
        }
    }

    [JsonObject(ItemRequired = Required.Always)]
    internal sealed class StorageRoot
    {
        // An empty path denotes the built-in per-user location, never the process directory.
        public string Path { get; set; } = "";
        public Guid Id { get; set; }
        public string[] Games { get; set; } = Array.Empty<string>();
        [JsonIgnore] public bool Local => Path.Length == 0;
        [JsonIgnore] public string Marker => System.IO.Path.Combine(Path, ".gi-storage-" + Id.ToString("N"));

        public void Validate()
        {
            if (Local != (Id == Guid.Empty) || (Local && Games.Length != 0) ||
                (!Local && !StoragePaths.Equal(Path, StoragePaths.Normalize(Path))))
                throw new InvalidDataException("Invalid game storage location.");
            StoragePaths.CheckNames(Games);
        }
    }

    internal enum MovePhase { Copy, Switch, Clean }
    internal enum MoveKind { Move, Add, Relink }

    [JsonObject(ItemRequired = Required.Always)]
    internal sealed class StorageMove
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public MoveKind Kind { get; set; }
        public MovePhase Phase { get; set; }
        public StorageRoot Destination { get; set; }
        public string[] Games { get; set; }
        public string[] Empty { get; set; } = Array.Empty<string>();
        public long Bytes { get; set; }

        public void Validate(StorageRoot active)
        {
            Destination.Validate();
            StoragePaths.CheckNames(Games);
            StoragePaths.CheckNames(Empty);
            var comparer = StringComparer.OrdinalIgnoreCase;
            bool valid = Id != Guid.Empty && Bytes >= 0 && Enum.IsDefined(typeof(MovePhase), Phase)
                && !Empty.Except(Games, comparer).Any();
            switch (Kind)
            {
                case MoveKind.Move:
                    valid &= !StoragePaths.Equal(active.Path, Destination.Path) && active.Id != Destination.Id &&
                        (active.Local || (Games.SequenceEqual(active.Games, comparer) && Empty.Length == 0)) &&
                        (Destination.Local || Games.SequenceEqual(Destination.Games, comparer));
                    break;
                case MoveKind.Add:
                    valid &= !active.Local && Destination.Id == active.Id && StoragePaths.Equal(Destination.Path, active.Path)
                        && !Games.Intersect(active.Games, comparer).Any()
                        && active.Games.Concat(Games).SequenceEqual(Destination.Games, comparer);
                    break;
                case MoveKind.Relink:
                    valid &= !active.Local && Destination.Id == active.Id && Empty.Length == 0
                        && Games.SequenceEqual(active.Games, comparer) && Games.SequenceEqual(Destination.Games, comparer)
                        && Phase == MovePhase.Switch;
                    break;
                default: valid = false; break;
            }
            if (!valid) throw new InvalidDataException("Invalid game storage migration record.");
        }
    }

    internal static class StoragePaths
    {
        internal static bool Equal(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        internal static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Regex.IsMatch(path, @"^[a-zA-Z]:[\\/]"))
                throw new IOException($"Select a local directory: {path}");
            string result = Path.GetFullPath(path).TrimEnd('\\');
            if (result.Length < 4 || result.Substring(2).Contains(":"))
                throw new IOException($"Select a folder, not the drive root: {path}");
            return result;
        }

        internal static void CheckNames(IEnumerable<string> games)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in games)
            {
                if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.StartsWith(".") ||
                    name.EndsWith(".") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)|^(Config|Games|TextSearchHistory|Diagnostics|out|DebugSamplingFrames|DebugSubtitlePresentation)$",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) || !names.Add(name))
                    throw new InvalidDataException($"Invalid or duplicate game directory: {name}");
            }
        }

        internal static void RequireSeparate(string a, string b)
        {
            if ((a + "\\").StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase)
                || (b + "\\").StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Overlapping game storage locations: {a} / {b}");
        }

        internal static void Physical(string path, bool allowMissing = false)
        {
            for (var d = new DirectoryInfo(path); d != null; d = d.Parent)
            {
                // Traversable parents need not grant access to open a handle.
                // Attribute queries still expose a reparse point on the path.
                try
                {
                    if ((File.GetAttributes(d.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                        != FileAttributes.Directory)
                        throw new IOException($"Expected an ordinary directory: {d.FullName}");
                }
                catch (Exception ex) when (allowMissing &&
                    (ex is FileNotFoundException || ex is DirectoryNotFoundException)) { }
            }
        }
    }
}
