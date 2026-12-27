using System;
using System.IO;
using System.Linq;
using GI_Subtitles.Core.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static GI_Test.TestGameDataStorage;

namespace GI_Test
{
    [TestClass]
    public class TestStorageRecovery
    {
        [TestMethod]
        public void RecoverAfterEverySwitchAndCleanupStepAcrossThreeMoves()
        {
            using (var paths = new TestFolders())
            {
                const string other = "OtherGame";
                string[] games = { Game, other };
                Write(paths.Local, other, Pack, "second game");
                foreach (string destination in new[] { paths.First, paths.Second, null })
                {
                    var storage = paths.Open();
                    string source = storage.Location;
                    string detach = storage.IsDefault ? "backup" : "unlinked";
                    storage.Schedule(games, destination);

                    // Interrupt the first game mid-switch and mid-cleanup while
                    // the second game still needs the same step on restart.
                    foreach (string step in new[] { "copied", detach, "published", "linked", "committed", "cleaned" })
                        Interrupt(paths, step);

                    var recovered = paths.RestartAndResume();
                    Assert.AreEqual(destination ?? paths.Local, recovered.Location);
                    recovered.Resume(null);
                    foreach (string game in games)
                    {
                        if (destination == null)
                            Assert.IsNull(DirectoryJunction.ReadTarget(Path.Combine(paths.Local, game)));
                        else
                            AssertMapping(paths.Local, destination, game);
                        if (source != paths.Local)
                            Assert.IsFalse(Directory.Exists(Path.Combine(source, game)));
                    }
                    Assert.IsFalse(Directory.EnumerateDirectories(paths.Local, ".old-*").Any());
                    Assert.IsFalse(Directory.EnumerateDirectories(recovered.Location, ".copy-*").Any());
                    Assert.AreEqual(Original, Read(paths.Local, Game));
                    Assert.AreEqual("second game", Read(paths.Local, other));
                }
            }
        }

        [TestMethod]
        public void InterruptedGameRegistrationAndDriveReconnectKeepAllGamesMapped()
        {
            using (var paths = new TestFolders())
            {
                const string imported = "ImportedGame";
                string[] games = { Game, imported, "EmptyGame" };
                paths.Open().Schedule(Games, paths.First);
                var storage = paths.RestartAndResume();
                Write(paths.Local, imported, Pack, "manually installed");
                Assert.IsTrue(storage.PrepareNewGames(games));
                Interrupt(paths, "backup");
                storage = paths.RestartAndResume();
                Assert.IsFalse(storage.PrepareNewGames(games));

                Directory.Move(paths.First, paths.Second);
                storage.Reconnect(paths.Second);
                Interrupt(paths, "unlinked");
                Interrupt(paths, "linked");
                Assert.AreEqual(paths.Second, paths.RestartAndResume().Location);
                foreach (string game in games) AssertMapping(paths.Local, paths.Second, game);
                Assert.AreEqual(Original, Read(paths.Local, Game));
                Assert.AreEqual("manually installed", Read(paths.Local, imported));
            }
        }

        [TestMethod]
        public void CleanupPreservesChangedSourceEvenWithMatchingLengthAndTimestamp()
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                paths.RestartAndResume().Schedule(Games, paths.Second);
                Interrupt(paths, "committed");

                string oldFile = Path.Combine(paths.First, Game, Pack);
                string changed = Original.Replace("1", "2");
                var timestamp = File.GetLastWriteTimeUtc(oldFile);
                File.WriteAllText(oldFile, changed);
                File.SetLastWriteTimeUtc(oldFile, timestamp);
                Assert.Throws<IOException>(() => paths.Open().Resume(null));
                Assert.IsTrue(paths.Open().HasPending);
                Assert.AreEqual(changed, Read(paths.First, Game));
                Assert.AreEqual(Original, Read(paths.Second, Game));

                // After reconciling both copies the same job can finish.
                Write(paths.Second, Game, Pack, changed);
                Assert.AreEqual(paths.Second, paths.RestartAndResume().Location);
                Assert.AreEqual(changed, Read(paths.Local, Game));
                Assert.IsFalse(Directory.Exists(Path.Combine(paths.First, Game)));
            }
        }

        [TestMethod]
        public void CorruptJournalCannotSilentlyResetOrOverwriteAnInterruptedMove()
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                Interrupt(paths, "backup");
                string file = Path.Combine(paths.Local, ".game-storage.json");
                string saved = File.ReadAllText(file);
                File.Move(file, file + ".saved");
                Assert.Throws<InvalidDataException>(() => paths.Open().EnsureGame(Game));
                Assert.IsFalse(Directory.Exists(paths.GamePath));
                File.Move(file + ".saved", file);
                foreach (string broken in new[] { "{", "{\"Version\":1}", "null" })
                {
                    File.WriteAllText(file, broken);
                    Assert.Throws<InvalidDataException>(() => paths.Open().Resume(null));
                    Assert.Throws<InvalidDataException>(() => paths.Open().EnsureGame(Game));
                    Assert.AreEqual(broken, File.ReadAllText(file));
                    Assert.IsFalse(Directory.Exists(paths.GamePath));
                }
                File.WriteAllText(file, saved);
                Assert.AreEqual(paths.First, paths.RestartAndResume().Location);
                Assert.AreEqual(Original, Read(paths.Local, Game));
            }
        }

        [TestMethod]
        public void ConflictOnResumeKeepsOriginalPathAndMissingCommittedJunctionIsRepaired()
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                Interrupt(paths, "copied");
                Write(paths.First, Game, Pack, "another installation");
                Assert.Throws<IOException>(() => paths.Open().Resume(null));
                Assert.AreEqual(Original, Read(paths.Local, Game));
                Assert.AreEqual("another installation", Read(paths.First, Game));
                Assert.IsNull(DirectoryJunction.ReadTarget(paths.GamePath));
                Directory.Move(Path.Combine(paths.First, Game), Path.Combine(paths.First, "personal"));
                Interrupt(paths, "committed");
                DirectoryJunction.Remove(paths.GamePath, Path.Combine(paths.First, Game));
                paths.RestartAndResume();
                AssertMapping(paths.Local, paths.First, Game);
                Assert.AreEqual(Original, Read(paths.Local, Game));
                Assert.AreEqual("another installation", Read(paths.First, "personal"));
            }
        }

        [TestMethod]
        public void CancelDuringCopyKeepsTheOriginalAndDoesNotPublishAPartialGame()
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                var restart = paths.Open();
                Assert.IsTrue(restart.CanCancel);
                Write(paths.First, "unexpected", Pack, "unrelated");
                Assert.Throws<IOException>(() => restart.Resume(null));
                paths.Open().CancelBeforeSwitch();
                Assert.IsFalse(paths.Open().HasPending);
                Assert.IsTrue(paths.Open().IsDefault);
                Assert.AreEqual(Original, Read(paths.Local, Game));
                Assert.AreEqual("unrelated", Read(paths.First, "unexpected"));
                Assert.IsFalse(Directory.Exists(Path.Combine(paths.First, Game)));
            }
        }

        [TestMethod]
        public void DownloadThroughOriginalPathCanReplaceFilesButNotLoseItsTarget()
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                var storage = paths.RestartAndResume();
                using (storage.HoldForDownload(Game))
                {
                    Assert.Throws<IOException>(() => Directory.Move(Path.Combine(paths.First, Game), paths.Second));
                    string file = Path.Combine(paths.GamePath, Pack);
                    File.WriteAllText(file + ".tmp", "updated");
                    File.Replace(file + ".tmp", file, null);
                    Assert.AreEqual("updated", Read(paths.First, Game));
                }
                Directory.Move(Path.Combine(paths.First, Game), paths.Second);
                Assert.Throws<IOException>(() => storage.HoldForDownload(Game));
                Assert.AreEqual("updated", File.ReadAllText(Path.Combine(paths.Second, Pack)));
            }
        }

        private static void Interrupt(TestFolders paths, string step)
        {
            var startup = paths.Open();
            startup.Checkpoint = reached =>
            {
                if (reached == step) throw new OperationCanceledException(step);
            };
            Assert.Throws<OperationCanceledException>(() => startup.Resume(null), step);
            var restarted = paths.Open();
            Assert.IsTrue(restarted.HasPending, step);
            Assert.IsFalse(restarted.CanCancel, step);
            Assert.Throws<InvalidOperationException>(() => restarted.CancelBeforeSwitch());
        }
    }
}
