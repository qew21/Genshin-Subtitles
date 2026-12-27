using System;
using System.IO;
using GI_Subtitles.Core.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestDirectoryJunction
    {
        [TestMethod]
        public void ChinesePathsAndReplacementsUseTheTargetAndUnlinkPreservesIt()
        {
            WithDirectories((link, target) =>
            {
                Assert.IsNull(DirectoryJunction.ReadTarget(link));
                Assert.IsNull(DirectoryJunction.ReadTarget(target));
                DirectoryJunction.Create(link, target + Path.DirectorySeparatorChar);
                Assert.AreEqual(target, DirectoryJunction.ReadTarget(link));
                string path = Path.Combine(link, "语言.json");
                File.WriteAllText(path, "old");
                File.WriteAllText(path + ".tmp", "new");
                File.Replace(path + ".tmp", path, path + ".bak");
                Assert.AreEqual("new", File.ReadAllText(Path.Combine(target, "语言.json")));
                File.Replace(path + ".bak", path, null);

                DirectoryJunction.Remove(link, target);
                Assert.IsFalse(Directory.Exists(link));
                Assert.AreEqual("old", File.ReadAllText(Path.Combine(target, "语言.json")));
            });
        }

        [TestMethod]
        public void OfflineTargetCanBeIdentifiedWithoutFollowingTheJunction()
        {
            WithDirectories((link, target) =>
            {
                DirectoryJunction.Create(link, target);
                // Simulate a disconnected drive with no destination at the stored path.
                Directory.Delete(target, false);
                Assert.AreEqual(target, DirectoryJunction.ReadTarget(link));
                Assert.Throws<IOException>(() => DirectoryJunction.Remove(link, target + "-other"));
                Assert.AreEqual(target, DirectoryJunction.ReadTarget(link));
                DirectoryJunction.Remove(link, target);
                Assert.IsNull(DirectoryJunction.ReadTarget(link));
                Assert.IsFalse(Directory.Exists(target));
            });
        }

        [TestMethod]
        public void ExistingFoldersAndJunctionsAreNeverReplacedOrRemovedByMistake()
        {
            WithDirectories((link, target) =>
            {
                Assert.Throws<IOException>(() => DirectoryJunction.Create(link, target + "-missing"));
                Directory.CreateDirectory(link);
                Assert.Throws<IOException>(() => DirectoryJunction.Create(link, target));
                Assert.Throws<IOException>(() => DirectoryJunction.Remove(link, target));
                Assert.IsTrue(Directory.Exists(link));
                Assert.IsNull(DirectoryJunction.ReadTarget(link));
                Directory.Delete(link, false);

                DirectoryJunction.Create(link, target);
                Assert.Throws<IOException>(() => DirectoryJunction.Create(link, target));
                Assert.Throws<IOException>(() => DirectoryJunction.Remove(link, target + "-unexpected"));
                Assert.AreEqual(target, DirectoryJunction.ReadTarget(link));
                DirectoryJunction.Remove(link, target);
                Assert.IsTrue(Directory.Exists(target));
            });
        }

        private static void WithDirectories(Action<string, string> run)
        {
            string id = "GI-Junction-" + Guid.NewGuid().ToString("N");
            string source = Path.Combine(Path.GetTempPath(), id);
            // Exercise different volumes on development machines where the
            // app and TEMP are on separate drives. Never enumerate other disks.
            string destination = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, id + "-data");
            string link = Path.Combine(source, "游戏 目录");
            string target = Path.Combine(destination, "新的 位置");
            Directory.CreateDirectory(source);
            try
            {
                Directory.CreateDirectory(target);
                run(link, target);
            }
            finally
            {
                if (DirectoryJunction.ReadTarget(link) != null) DirectoryJunction.Remove(link, target);
                else if (Directory.Exists(link)) Directory.Delete(link, false);
                if (Directory.Exists(target))
                {
                    string file = Path.Combine(target, "语言.json");
                    foreach (string suffix in new[] { "", ".tmp", ".bak" }) File.Delete(file + suffix);
                    Directory.Delete(target, false);
                }
                if (Directory.Exists(destination)) Directory.Delete(destination, false);
                Directory.Delete(source, false);
            }
        }
    }
}
