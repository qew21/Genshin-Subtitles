using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GI_Subtitles.Core.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestGameDataStorage
    {
        internal const string Game = "Genshin";
        internal const string Pack = "TextMapCHS.json";
        internal const string Original = "{\"1\":\"你好，旅行者\"}";
        internal static readonly string[] Games = { Game };

        [TestMethod]
        public void UsageReadsOnlyCatalogGameLengthsAndLeavesUninstalledGamesAlone()
        {
            using (var paths = new TestFolders())
            {
                const string added = "NewGame";
                Write(paths.Local, Game, @"audio\中文\voice.wav", "voice");
                Write(paths.Local, "CustomGame", Pack, "data");
                Write(paths.Local, "Genshin-bak", Pack, "personal backup");
                Write(paths.First, Game, Pack, "outside the catalog");
                DirectoryJunction.Create(Path.Combine(paths.Local, "Unknown"), Path.Combine(paths.First, Game));
                File.WriteAllText(Path.Combine(paths.Local, "Config.json"), "settings");

                string pack = Path.Combine(paths.GamePath, Pack);
                long gameBytes = new FileInfo(pack).Length + 5;
                using (File.Open(pack, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var usage = paths.Open().ReadUsage(new[] { Game, "genshin", "CustomGame", added });
                    Assert.IsTrue(usage.IsDefault);
                    Assert.AreEqual(paths.Local, usage.Location);
                    Assert.IsTrue(usage.FreeBytesOnC >= 0);
                    Assert.AreEqual(3, usage.BytesByGame.Count);
                    Assert.AreEqual(gameBytes, usage.BytesByGame[Game]);
                    Assert.AreEqual(4L, usage.BytesByGame["CustomGame"]);
                    Assert.AreEqual(0L, usage.BytesByGame[added]);
                    Assert.AreEqual(gameBytes + 4, usage.TotalBytes);
                }
                Assert.IsFalse(Directory.Exists(Path.Combine(paths.Local, added)));
                Assert.IsFalse(File.Exists(Path.Combine(paths.Local, ".game-storage.json")));
                Assert.AreEqual(Original, Read(paths.Local, Game));
            }
        }

        [TestMethod]
        [DataRow("inspect")]
        [DataRow("schedule")]
        [DataRow("register")]
        [Timeout(30000)]
        public void MigrationWaitsForUsageHandlesWithoutBlockingGameSelection(string operation)
        {
            using (var paths = new TestFolders())
            using (var scanning = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            using (var started = new ManualResetEventSlim())
            {
                var storage = paths.Open();
                const string added = "CustomGame";
                if (operation == "register")
                {
                    storage.Schedule(Games, paths.First);
                    storage = paths.RestartAndResume();
                    Write(paths.Local, added, Pack, "custom");
                }

                string pausedGame = operation == "register" ? added : Game;
                storage.Checkpoint = step =>
                {
                    if (step != "usage-directory:" + pausedGame) return;
                    scanning.Set();
                    if (!release.Wait(10000)) throw new TimeoutException("Usage scan did not resume.");
                };
                var usage = Task.Run(() => storage.ReadUsage(new[] { Game, added }));
                Task request = null;
                try
                {
                    Assert.IsTrue(scanning.Wait(5000));
                    request = Task.Run(() =>
                    {
                        started.Set();
                        if (operation == "inspect")
                            Assert.AreEqual(1, storage.Inspect(Games, paths.Local).GameCount);
                        else if (operation == "schedule")
                            storage.Schedule(Games, paths.First);
                        else
                            storage.EnsureGame(added);
                    });
                    Assert.IsTrue(started.Wait(5000));
                    Assert.IsFalse(request.Wait(150), "Preflight must wait for the directory handle.");
                    storage.EnsureGame(Game);
                    Assert.IsFalse(usage.IsCompleted, "Selecting an existing game must not wait for a scan.");
                }
                finally
                {
                    release.Set();
                    usage.GetAwaiter().GetResult();
                    request?.GetAwaiter().GetResult();
                }
                Assert.AreEqual(operation == "schedule", storage.HasPending);
                if (operation == "register") Assert.AreEqual("custom", Read(paths.First, added));
                Assert.AreEqual(Original, Read(paths.Local, Game));
            }
        }

        [TestMethod]
        public void UsageCountsDelistedAndNewGamesExactlyOnceBeforeAndAfterRegistration()
        {
            using (var paths = new TestFolders())
            {
                const string old = "OldGame", added = "NewGame";
                Write(paths.Local, old, Pack, "old");
                paths.Open().Schedule(new[] { Game, old }, paths.First);
                var storage = paths.RestartAndResume();
                Write(paths.Local, added, Pack, "new game");
                Write(paths.First, "Unmanaged", Pack, "not a registered game");
                var catalog = new[] { Game, "genshin", added };
                long gameBytes = new FileInfo(Path.Combine(paths.First, Game, Pack)).Length;

                void CheckUsage(GameStorageUsage usage)
                {
                    Assert.IsFalse(usage.IsDefault);
                    Assert.AreEqual(paths.First, usage.Location);
                    Assert.AreEqual(3, usage.BytesByGame.Count);
                    Assert.AreEqual(gameBytes, usage.BytesByGame[Game]);
                    Assert.AreEqual(3L, usage.BytesByGame[old]);
                    Assert.AreEqual(8L, usage.BytesByGame[added]);
                    Assert.AreEqual(gameBytes + 11, usage.TotalBytes);
                }

                CheckUsage(storage.ReadUsage(catalog));
                Assert.IsFalse(storage.HasPending);
                Assert.IsNull(DirectoryJunction.ReadTarget(Path.Combine(paths.Local, added)));
                Assert.IsFalse(Directory.Exists(Path.Combine(paths.First, added)));
                Assert.IsTrue(storage.PrepareNewGames(catalog));
                Assert.Throws<IOException>(() => storage.ReadUsage(catalog));
                storage = paths.RestartAndResume();
                AssertMapping(paths.Local, paths.First, added);
                CheckUsage(storage.ReadUsage(catalog));
            }
        }

        [TestMethod]
        public void UsageRejectsUnmanagedLinksAndInvalidNames()
        {
            using (var paths = new TestFolders())
            {
                Write(paths.First, Game, Pack, "external");
                string outside = Path.Combine(paths.First, Game);
                DirectoryJunction.Create(Path.Combine(paths.Local, "Manual"), outside);
                DirectoryJunction.Create(Path.Combine(paths.GamePath, "audio"), outside);
                var storage = paths.Open();
                Assert.Throws<InvalidDataException>(() => storage.ReadUsage(new[] { ".." }));
                Assert.Throws<IOException>(() => storage.ReadUsage(new[] { "Manual" }));
                Assert.Throws<IOException>(() => storage.ReadUsage(Games));
                Assert.AreEqual("external", Read(paths.First, Game));
            }
        }

        [TestMethod]
        public void UsageRejectsMissingMappingsAndReplacementDrivesWithoutRepairingThem()
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                var storage = paths.RestartAndResume();
                string target = Path.Combine(paths.First, Game);
                DirectoryJunction.Remove(paths.GamePath, target);
                Assert.Throws<IOException>(() => storage.ReadUsage(Games));
                Assert.IsNull(DirectoryJunction.ReadTarget(paths.GamePath));

                DirectoryJunction.Create(paths.GamePath, target);
                Directory.Move(paths.First, paths.Second);
                Write(paths.First, Game, Pack, "different disk");
                Assert.Throws<IOException>(() => storage.ReadUsage(Games));
                Assert.AreEqual("different disk", Read(paths.First, Game));
                Assert.AreEqual(Original, Read(paths.Second, Game));
            }
        }

        [TestMethod]
        public void MoveAgainAndRestoreIncludeNewAndDelistedGamesButLeaveUserFilesAlone()
        {
            using (var paths = new TestFolders())
            {
                const string delisted = "OldGame";
                const string added = "NewGame";
                Write(paths.Local, delisted, Pack, "old game");
                Write(paths.Local, Game, @"audio\中文\voice.wav", "voice");
                Write(paths.Local, "Genshin-bak", Pack, "personal backup");
                File.WriteAllText(Path.Combine(paths.Local, "Config.json"), "settings");
                File.WriteAllText(Path.Combine(paths.Local, "Favorites.sqlite3"), "favorites");
                string[] initial = { Game, delisted };
                var storage = paths.Open();
                Assert.IsTrue(storage.IsDefault);
                Assert.AreEqual(paths.Local, storage.Location);
                var report = storage.Inspect(initial, storage.Location);
                Assert.AreEqual(2, report.GameCount);
                Assert.AreEqual(StorageTree.Measure(Path.Combine(paths.Local, Game)) +
                    StorageTree.Measure(Path.Combine(paths.Local, delisted)), report.Bytes);

                Directory.CreateDirectory(paths.First);
                storage.Schedule(initial, paths.First);
                Assert.IsTrue(storage.HasPending);
                Assert.IsNull(DirectoryJunction.ReadTarget(paths.GamePath));
                storage = paths.RestartAndResume();
                Assert.IsFalse(storage.IsDefault);
                Assert.AreEqual(paths.First, storage.Location);
                AssertMapping(paths.Local, paths.First, Game);
                AssertMapping(paths.Local, paths.First, delisted);
                Assert.AreEqual("voice", File.ReadAllText(Path.Combine(paths.First, Game, @"audio\中文\voice.wav")));

                // The catalog changes after the first migration. No second
                // location prompt should be needed for a new game.
                storage = paths.Open();
                storage.EnsureGame(added);
                AssertMapping(paths.Local, paths.First, added);
                Write(paths.Local, added, Pack, "new game");
                storage.EnsureGame(added);
                Assert.AreEqual("new game", Read(paths.First, added));
                File.WriteAllText(Path.Combine(paths.GamePath, Pack), "updated after move");
                Assert.AreEqual("updated after move", Read(paths.First, Game));

                storage.Schedule(new[] { Game, added }, paths.Second);
                storage = paths.RestartAndResume();
                Assert.AreEqual(paths.Second, storage.Location);
                foreach (string game in new[] { Game, delisted, added })
                {
                    AssertMapping(paths.Local, paths.Second, game);
                    Assert.IsFalse(Directory.Exists(Path.Combine(paths.First, game)));
                }
                Assert.AreEqual("old game", Read(paths.Second, delisted));
                Assert.AreEqual("new game", Read(paths.Second, added));
                Assert.AreEqual("updated after move", Read(paths.Second, Game));
                Assert.AreEqual("personal backup", Read(paths.Local, "Genshin-bak"));
                Assert.IsNull(DirectoryJunction.ReadTarget(Path.Combine(paths.Local, "Genshin-bak")));
                Assert.IsFalse(Directory.Exists(Path.Combine(paths.Second, "Genshin-bak")));
                Assert.AreEqual("settings", File.ReadAllText(Path.Combine(paths.Local, "Config.json")));
                Assert.AreEqual("favorites", File.ReadAllText(Path.Combine(paths.Local, "Favorites.sqlite3")));
                Assert.IsFalse(File.Exists(Path.Combine(paths.Second, "Config.json")));
                Assert.IsFalse(File.Exists(Path.Combine(paths.Second, "Favorites.sqlite3")));

                storage.Schedule(Games, null);
                storage = paths.RestartAndResume();
                Assert.IsTrue(storage.IsDefault);
                Assert.AreEqual(paths.Local, storage.Location);
                foreach (string game in new[] { Game, delisted, added })
                {
                    Assert.IsNull(DirectoryJunction.ReadTarget(Path.Combine(paths.Local, game)));
                    Assert.IsFalse(Directory.Exists(Path.Combine(paths.Second, game)));
                }
                Assert.AreEqual("updated after move", Read(paths.Local, Game));
                Assert.AreEqual("voice", File.ReadAllText(Path.Combine(paths.GamePath, @"audio\中文\voice.wav")));
                Assert.AreEqual("old game", Read(paths.Local, delisted));
                Assert.AreEqual("new game", Read(paths.Local, added));
            }
        }

        [TestMethod]
        public void OverlappingAndOccupiedLocationsAreRejectedBeforeAnyFilesChange()
        {
            using (var paths = new TestFolders())
            {
                Write(paths.First, Game, Pack, "someone else's file");
                var storage = paths.Open();
                foreach (string bad in new[] { paths.First, Path.Combine(paths.Local, "target"),
                    Path.Combine(paths.GamePath, "target") })
                {
                    Assert.Throws<Exception>(() => storage.Schedule(Games, bad));
                    Assert.IsFalse(paths.Open().HasPending);
                    Assert.AreEqual(Original, Read(paths.Local, Game));
                    Assert.AreEqual("someone else's file", Read(paths.First, Game));
                }

                storage.Schedule(Games, paths.Second);
                storage = paths.RestartAndResume();
                Assert.Throws<Exception>(() => storage.Schedule(Games, Path.Combine(paths.Second, "nested")));
                Assert.IsFalse(paths.Open().HasPending);
                AssertMapping(paths.Local, paths.Second, Game);
                Assert.AreEqual(Original, Read(paths.Local, Game));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ScheduledDestinationCannotBeReplacedByAnEmptyFolderAtTheSamePath(bool interruptedCopy)
        {
            using (var paths = new TestFolders())
            {
                // Two files guarantee a progress notification before the last byte.
                Write(paths.Local, Game, "extra.txt", "more data");
                paths.Open().Schedule(Games, paths.First);
                string marker = Directory.EnumerateDirectories(paths.First, ".gi-storage-*").Single();
                var state = GameStorageState.Load(Path.Combine(paths.Local, ".game-storage.json"));
                Assert.AreEqual(state.Pending.Destination.Marker, marker);
                Assert.AreEqual(marker, Directory.EnumerateFileSystemEntries(paths.First).Single());
                if (interruptedCopy)
                {
                    var stop = new StopAfterBlock();
                    Assert.Throws<IOException>(() => paths.Open().Resume(stop));
                    Assert.IsTrue(stop.Interrupted);
                }

                // Simulate a replacement drive taking the original drive letter.
                Directory.Move(paths.First, paths.Second);
                Directory.CreateDirectory(paths.First);
                Assert.Throws<IOException>(() => paths.Open().Resume(null));
                Assert.IsTrue(paths.Open().CanCancel);
                Assert.IsTrue(paths.Open().IsDefault);
                Assert.IsFalse(Directory.EnumerateFileSystemEntries(paths.First).Any());
                Assert.IsNull(DirectoryJunction.ReadTarget(paths.GamePath));
                Assert.AreEqual(Original, Read(paths.Local, Game));
                Assert.AreEqual("more data", File.ReadAllText(Path.Combine(paths.GamePath, "extra.txt")));

                Directory.Delete(paths.First, recursive: false);
                Directory.Move(paths.Second, paths.First);
                Assert.AreEqual(paths.First, paths.RestartAndResume().Location);
                Assert.AreEqual(marker, Directory.EnumerateDirectories(paths.First, ".gi-storage-*").Single());
                AssertMapping(paths.Local, paths.First, Game);
                Assert.AreEqual(Original, Read(paths.First, Game));
                Assert.AreEqual("more data", File.ReadAllText(Path.Combine(paths.First, Game, "extra.txt")));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void FailedFirstScheduleLeavesNoPendingMoveOrDestinationMarkerAndCanRetry(bool occupiedGuard)
        {
            using (var paths = new TestFolders())
            {
                string journal = Path.Combine(paths.Local, ".game-storage.json");
                string guard = journal + ".active";
                Directory.CreateDirectory(paths.First);
                if (occupiedGuard) File.WriteAllText(guard, "unrelated");
                else new GameStorageState().Save(journal);

                // Allow reading the existing default record but deny atomic replacement.
                using (occupiedGuard ? null : File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.Throws<IOException>(() => paths.Open().Schedule(Games, paths.First));
                }
                if (occupiedGuard)
                {
                    Assert.AreEqual("unrelated", File.ReadAllText(guard));
                    File.Delete(guard);
                }
                Assert.IsFalse(paths.Open().HasPending);
                Assert.IsTrue(paths.Open().IsDefault);
                Assert.IsFalse(Directory.EnumerateFiles(paths.Local, ".game-storage.json.*.tmp").Any());
                Assert.IsFalse(Directory.EnumerateFileSystemEntries(paths.First).Any());
                Assert.IsNull(DirectoryJunction.ReadTarget(paths.GamePath));
                Assert.AreEqual(Original, Read(paths.Local, Game));

                paths.Open().Schedule(Games, paths.First);
                Assert.AreEqual(paths.First, paths.RestartAndResume().Location);
                AssertMapping(paths.Local, paths.First, Game);
                Assert.AreEqual(Original, Read(paths.First, Game));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void LockedObsoleteMarkerCannotInvalidateTheCommittedMove(bool returningHome)
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                var storage = paths.RestartAndResume();
                string oldMarker = Directory.EnumerateDirectories(paths.First, ".gi-storage-*").Single();
                storage.Schedule(Games, returningHome ? null : paths.Second);
                if (!returningHome)
                {
                    string newMarker = Directory.EnumerateDirectories(paths.Second, ".gi-storage-*").Single();
                    Assert.AreNotEqual(Path.GetFileName(oldMarker), Path.GetFileName(newMarker));
                }
                using (DirectoryJunction.HoldDirectory(oldMarker))
                {
                    storage = paths.RestartAndResume();
                    Assert.IsTrue(Directory.Exists(oldMarker));
                    Assert.AreEqual(returningHome ? paths.Local : paths.Second, storage.Location);
                    Assert.AreEqual(returningHome, storage.IsDefault);
                    if (returningHome) Assert.IsNull(DirectoryJunction.ReadTarget(paths.GamePath));
                    else AssertMapping(paths.Local, paths.Second, Game);
                    Assert.AreEqual(Original, Read(paths.Local, Game));
                    Assert.IsFalse(Directory.Exists(Path.Combine(paths.First, Game)));
                }
                paths.Open().Validate();
                Assert.IsFalse(paths.Open().HasPending);
            }
        }

        [TestMethod]
        public void DisconnectedDriveNeverRecreatesLocalDataAndOnlyItsOwnStoreCanReconnect()
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                paths.RestartAndResume();
                Directory.Move(paths.First, paths.Second);
                var storage = paths.Open();
                Assert.Throws<Exception>(() => storage.Validate());
                Assert.Throws<Exception>(() => storage.EnsureGame("NewGame"));
                Assert.IsFalse(Directory.Exists(paths.First));
                Assert.IsFalse(Directory.Exists(Path.Combine(paths.Local, "NewGame")));
                Assert.AreEqual(Path.Combine(paths.First, Game), DirectoryJunction.ReadTarget(paths.GamePath));

                // A different volume can take the old drive letter. The same
                // game and file names do not identify the user's store.
                Write(paths.First, Game, Pack, "different disk");
                Assert.Throws<Exception>(() => storage.Validate());
                Assert.Throws<Exception>(() => storage.Reconnect(paths.First));
                Assert.IsFalse(paths.Open().HasPending);
                storage.Reconnect(paths.Second);
                storage = paths.RestartAndResume();
                Assert.AreEqual(paths.Second, storage.Location);
                AssertMapping(paths.Local, paths.Second, Game);
                Assert.AreEqual(Original, Read(paths.Local, Game));
                Assert.AreEqual("different disk", Read(paths.First, Game));
                storage.EnsureGame("NewGame");
                AssertMapping(paths.Local, paths.Second, "NewGame");
            }
        }

        [TestMethod]
        public void MigrationDoesNotTakeOwnershipOfAManuallyLinkedGame()
        {
            using (var paths = new TestFolders())
            {
                string manual = Path.Combine(paths.Local, "ManualGame");
                Write(paths.First, Game, Pack, "external file");
                string existing = Path.Combine(paths.First, Game);
                DirectoryJunction.Create(manual, existing);
                var storage = paths.Open();
                Assert.Throws<Exception>(() => storage.Schedule(new[] { Game, "ManualGame" }, paths.Second));
                Assert.IsFalse(paths.Open().HasPending);
                Assert.AreEqual(existing, DirectoryJunction.ReadTarget(manual));
                Assert.AreEqual("external file", Read(paths.First, Game));
                Assert.AreEqual(Original, Read(paths.Local, Game));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void InterruptedCopyResumesFromDiskWithoutLosingOriginalBytes(bool returningHome)
        {
            using (var paths = new TestFolders())
            {
                var bytes = new byte[1024 * 1024 + 71];
                new Random(872).NextBytes(bytes);
                File.WriteAllBytes(Path.Combine(paths.GamePath, Pack), bytes);
                var storage = paths.Open();
                if (returningHome)
                {
                    storage.Schedule(Games, paths.First);
                    storage = paths.RestartAndResume();
                }
                string source = returningHome ? paths.First : paths.Local;
                string destination = returningHome ? paths.Local : paths.First;
                storage.Schedule(Games, returningHome ? null : paths.First);
                var stop = new StopAfterBlock();
                Assert.Throws<Exception>(() => paths.Open().Resume(stop));
                Assert.IsTrue(stop.Interrupted);
                Assert.IsTrue(paths.Open().HasPending);
                Assert.IsTrue(bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(source, Game, Pack))));

                storage = paths.RestartAndResume();
                Assert.AreEqual(destination, storage.Location);
                Assert.AreEqual(returningHome, storage.IsDefault);
                Assert.IsTrue(bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(destination, Game, Pack))));
                Assert.IsTrue(bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(paths.GamePath, Pack))));
            }
        }

        // Synchronous progress makes the interruption deterministic and keeps it
        // on the copy stack, including on very fast SSDs.
        private sealed class StopAfterBlock : IProgress<StorageProgress>
        {
            internal bool Interrupted { get; private set; }
            public void Report(StorageProgress value)
            {
                if (value.CompletedBytes <= 0 || value.CompletedBytes >= value.TotalBytes) return;
                Interrupted = true;
                throw new IOException("Simulated interruption during a file copy.");
            }
        }

        internal static void AssertMapping(string local, string location, string game)
        {
            string target = Path.Combine(location, game);
            Assert.IsTrue(Directory.Exists(target));
            Assert.AreEqual(target, DirectoryJunction.ReadTarget(Path.Combine(local, game)));
        }

        internal static string Read(string root, string game) => File.ReadAllText(Path.Combine(root, game, Pack));

        internal static void Write(string root, string game, string name, string value)
        {
            string path = Path.Combine(root, game, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, value);
        }

        internal sealed class TestFolders : IDisposable
        {
            private readonly string _external;
            internal string Local { get; }
            internal string GamePath => Path.Combine(Local, Game);
            internal string First => Path.Combine(_external, "位置 A");
            internal string Second => Path.Combine(_external, "位置 B");

            internal TestFolders()
            {
                string id = "GI-Storage-" + Guid.NewGuid().ToString("N");
                Local = Path.Combine(Path.GetTempPath(), id);
                _external = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, id + "-data");
                Assert.IsFalse(Directory.Exists(Local) || Directory.Exists(_external));
                Directory.CreateDirectory(_external);
                Write(Local, Game, Pack, Original);
            }

            internal GameDataStorage Open() => new GameDataStorage(Local);

            internal GameDataStorage RestartAndResume()
            {
                var startup = Open();
                Assert.IsTrue(startup.HasPending);
                startup.Resume(null);
                var restarted = Open();
                Assert.IsFalse(restarted.HasPending);
                restarted.Validate();
                return restarted;
            }

            public void Dispose()
            {
                DeleteTestFolder(new DirectoryInfo(Local));
                DeleteTestFolder(new DirectoryInfo(_external));
            }

            private static void DeleteTestFolder(DirectoryInfo directory)
            {
                // Allow nested physical test folders only. Never enumerate a
                // junction, including a dangling link after an interrupted test.
                string target = DirectoryJunction.ReadTarget(directory.FullName);
                if (target != null)
                {
                    DirectoryJunction.Remove(directory.FullName, target);
                    return;
                }
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    if (entry is DirectoryInfo child) DeleteTestFolder(child);
                    else
                    {
                        Assert.IsFalse((entry.Attributes & FileAttributes.ReparsePoint) != 0);
                        File.Delete(entry.FullName);
                    }
                }
                Directory.Delete(directory.FullName, false);
            }
        }
    }
}
