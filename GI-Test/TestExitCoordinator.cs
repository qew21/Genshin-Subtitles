using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GI_Subtitles.Core.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestExitCoordinator
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ExitWaitsForPublicationAndCancelsOnRollback(bool lockLastFile)
        {
            int launches = 0, shutdowns = 0;
            var guard = new ExitCoordinator(() => ++shutdowns);
            using (var resume = new ManualResetEventSlim())
            {
                var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var publishing = guard.PublishAsync(() =>
                {
                    started.SetResult(true);
                    if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                    TestUiLanguageResources.WithPackBatch("StarRail", batch =>
                    {
                        const string updated = "{\"1\":\"new\"}";
                        var paths = batch.Files.Select(f => f.Path).ToArray();
                        foreach (var path in paths)
                        {
                            File.WriteAllText(path, "old");
                            File.WriteAllText(batch.StagingPath(path), updated);
                        }
                        if (lockLastFile)
                        {
                            using (File.Open(paths.Last(), FileMode.Open, FileAccess.Read, FileShare.None))
                                Assert.Throws<IOException>(() => batch.Install());
                            foreach (var path in paths) Assert.AreEqual("old", File.ReadAllText(path));
                            throw new IOException("Rolled back");
                        }
                        batch.Install();
                        foreach (var path in paths) Assert.AreEqual(updated, File.ReadAllText(path));
                        Assert.AreEqual(0, launches);
                    }, "CHS", "EN");
                });
                await started.Task;
                Task<bool> exit;
                try
                {
                    Assert.IsFalse(guard.TryCloseWindow());
                    exit = guard.RequestAsync(() => ++launches);
                    Assert.IsFalse(exit.IsCompleted);
                    Assert.IsFalse(await guard.RequestAsync());
                    Assert.IsFalse(await guard.PublishAsync(() => Assert.Fail()));
                    Assert.IsFalse(guard.TryCloseWindow());
                    Assert.AreEqual(0, shutdowns);
                }
                finally { resume.Set(); }
                try
                {
                    Assert.IsTrue(await publishing);
                    Assert.IsFalse(lockLastFile);
                }
                catch (IOException ex) when (lockLastFile && ex.Message == "Rolled back") { }
                Assert.AreEqual(!lockLastFile, await exit);
                Assert.AreEqual(!lockLastFile, await guard.WillCloseAsync());
                Assert.IsFalse(guard.IsPublishing);
                Assert.AreEqual(lockLastFile ? 0 : 1, launches);
                Assert.AreEqual(launches, shutdowns);
                if (lockLastFile)
                {
                    Assert.IsTrue(await guard.PublishAsync(() => { }));
                    Assert.IsTrue(await guard.RequestAsync());
                }
                Assert.IsTrue(guard.TryCloseWindow());
                Assert.IsFalse(await guard.RequestAsync());
                Assert.AreEqual(1, shutdowns);
            }
        }

        [TestMethod]
        public async Task FailedUpdaterAllowsReloadAndAnotherExitAfterPublication()
        {
            int shutdowns = 0;
            var guard = new ExitCoordinator(() => ++shutdowns);
            using (var resume = new ManualResetEventSlim())
            {
                var publication = guard.PublishAsync(() =>
                {
                    if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                });
                var exit = guard.RequestAsync(() => throw new IOException("Installer failed"));
                var decision = guard.WillCloseAsync();
                Assert.IsFalse(decision.IsCompleted);
                resume.Set();
                Assert.IsTrue(await publication);
                try { await exit; Assert.Fail(); }
                catch (IOException ex) { Assert.AreEqual("Installer failed", ex.Message); }
                Assert.IsFalse(await decision);
                Assert.IsFalse(guard.ExitRequested);
                Assert.AreEqual(0, shutdowns);
                Assert.IsTrue(await guard.RequestAsync());
                Assert.AreEqual(1, shutdowns);
            }
        }

        [TestMethod]
        public async Task ClosingDuringDownloadPreventsLatePublication()
        {
            var guard = new ExitCoordinator(() => Assert.Fail());
            Assert.IsTrue(guard.TryCloseWindow());
            Assert.IsFalse(await guard.PublishAsync(() => Assert.Fail()));
            Assert.IsFalse(await guard.RequestAsync());
            Assert.IsTrue(await guard.WillCloseAsync());
        }
    }
}
