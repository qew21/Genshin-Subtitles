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
        [DataRow(true, "copy")]
        [DataRow(true, "unlinked")]
        [DataRow(true, "linked")]
        [DataRow(true, "cleaned")]
        [DataRow(false, "copy")]
        [DataRow(false, "backup")]
        [DataRow(false, "linked")]
        [DataRow(false, "cleaned")]
        public void ChangedDriveDuringMoveResumesWithBothGames(bool sourceMoved, string step)
        {
            using (var paths = new TestFolders())
            {
                const string other = "OtherGame";
                string[] games = { Game, other };
                Write(paths.Local, other, Pack, "second game");
                // A local source is renamed to a backup. External sources
                // instead leave a junction to detach during the switch.
                if (step != "backup")
                {
                    paths.Open().Schedule(games, paths.First);
                    paths.RestartAndResume();
                }
                paths.Open().Schedule(games, paths.Second);
                if (step == "copy")
                    Assert.Throws<OperationCanceledException>(() => paths.Open().Resume(new InterruptCopy()));
                else
                    Interrupt(paths, step);

                string moved = ReconnectMovedRoot(paths, sourceMoved ? paths.First : paths.Second);
                string destination = sourceMoved ? paths.Second : moved;
                Assert.AreEqual(destination, paths.Open().Location);
                foreach (string game in games)
                {
                    AssertMapping(paths.Local, destination, game);
                    Assert.IsFalse(Directory.Exists(Path.Combine(sourceMoved ? moved : paths.First, game)));
                }
                Assert.AreEqual(Original, Read(paths.Local, Game));
                Assert.AreEqual("second game", Read(paths.Local, other));
                Assert.IsFalse(Directory.EnumerateDirectories(paths.Local, ".old-*").Any());
                Assert.IsFalse(Directory.EnumerateDirectories(destination, ".copy-*").Any());
            }
        }

        [TestMethod]
        [DataRow("linked")]
        [DataRow("cleaned")]
        public void SwappedDriveLettersRebindBothMarkersTogether(string phase)
        {
            using (var paths = new TestFolders())
            {
                string[] games = { Game, "SecondGame" };
                Write(paths.Local, games[1], Pack, "other");
                paths.Open().Schedule(games, paths.First);
                paths.RestartAndResume().Schedule(games, paths.Second);
                Interrupt(paths, phase);
                string temp = paths.First + "-swap";
                Directory.Move(paths.First, temp);
                Directory.Move(paths.Second, paths.First);
                Directory.Move(temp, paths.Second);
                Assert.IsTrue(paths.Open().CanReconnect);
                paths.Open().Reconnect(paths.First);
                Assert.AreEqual(paths.First, paths.RestartAndResume().Location);
                foreach (string name in games) AssertMapping(paths.Local, paths.First, name);
                Assert.AreEqual(Original, Read(paths.Local, Game));
                Assert.AreEqual("other", Read(paths.Local, games[1]));
            }
        }

        [TestMethod]
        public void ReconnectAllowsSelectingPhysicalRootBehindAManualJunction()
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                var storage = paths.RestartAndResume();
                Directory.Move(paths.First, paths.Second);
                DirectoryJunction.Create(paths.First, paths.Second);
                Assert.Throws<IOException>(() => storage.Validate());
                Assert.IsTrue(storage.CanReconnect);
                Assert.Throws<IOException>(() => storage.Reconnect(paths.First));
                storage.Reconnect(paths.Second);
                paths.RestartAndResume();
                AssertMapping(paths.Local, paths.Second, Game);
                Assert.AreEqual(paths.Second, DirectoryJunction.ReadTarget(paths.First));
                Assert.AreEqual(Original, Read(paths.Local, Game));
            }
        }

        [TestMethod]
        public void DriveChangesMidRegistrationAndAgainDuringRelink()
        {
            using (var paths = new TestFolders())
            {
                const string imported = "ImportedGame";
                string[] games = { Game, imported, "EmptyGame" };
                paths.Open().Schedule(Games, paths.First);
                var storage = paths.RestartAndResume();
                Write(paths.Local, imported, Pack, "imported pack");
                Assert.IsTrue(storage.PrepareNewGames(games));
                Interrupt(paths, "linked");
                string current = ReconnectMovedRoot(paths, paths.First);
                storage = paths.Open();
                Assert.AreEqual(current, storage.Location);
                foreach (string game in games) AssertMapping(paths.Local, current, game);
                Assert.IsFalse(storage.PrepareNewGames(games));

                // One junction already targets the new letter, others still
                // point to the previous one when the drive moves again.
                Directory.Move(current, paths.Second);
                storage.Reconnect(paths.Second);
                Interrupt(paths, "linked");
                string final = ReconnectMovedRoot(paths, paths.Second);
                Assert.AreEqual(final, paths.Open().Location);
                foreach (string game in games) AssertMapping(paths.Local, final, game);
                Assert.AreEqual(Original, Read(paths.Local, Game));
                Assert.AreEqual("imported pack", Read(paths.Local, imported));
            }
        }

        private static string ReconnectMovedRoot(TestFolders paths, string oldRoot)
        {
            string moved = oldRoot + "-moved";
            Directory.Move(oldRoot, moved);
            Write(oldRoot, Game, Pack, "different disk");
            Assert.Throws<IOException>(() => paths.Open().Resume(null));
            Assert.IsTrue(paths.Open().CanReconnect);
            Assert.Throws<IOException>(() => paths.Open().Reconnect(oldRoot));
            Assert.IsTrue(paths.Open().CanReconnect);
            paths.Open().Reconnect(moved);
            paths.RestartAndResume();
            Assert.AreEqual("different disk", Read(oldRoot, Game));
            return moved;
        }

        private sealed class InterruptCopy : IProgress<StorageProgress>
        {
            public void Report(StorageProgress value)
            {
                if (value.CompletedBytes > 0 && value.CompletedBytes < value.TotalBytes)
                    throw new OperationCanceledException();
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
        public void MissingCopyTargetCanStillBeCancelledWithoutRecreatingIt()
        {
            using (var paths = new TestFolders())
            {
                paths.Open().Schedule(Games, paths.First);
                Directory.Move(paths.First, paths.Second);
                var storage = paths.Open();
                Assert.IsTrue(storage.CanReconnect);
                Assert.IsTrue(storage.CanCancel);
                storage.CancelBeforeSwitch();
                paths.Open().Validate();
                Assert.IsFalse(paths.Open().HasPending);
                Assert.IsFalse(Directory.Exists(paths.First));
                Assert.AreEqual(Original, Read(paths.Local, Game));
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
