using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using GI_Subtitles.Core.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace GI_Test
{
    [TestClass]
    public class TestStorageTree
    {
        [TestMethod]
        public void CopiesNestedFilesEmptyFoldersAndIndexDatesAndReportsFileBytes()
        {
            WithFolders((source, stage) =>
            {
                var nested = Path.Combine(source, "嵌套 空格");
                Directory.CreateDirectory(Path.Combine(nested, "empty"));
                var data = Path.Combine(nested, "TextMapEN.json");
                var bytes = new byte[1024 * 1024 + 17];
                new Random(22).NextBytes(bytes);
                File.WriteAllBytes(data, bytes);
                File.SetLastWriteTimeUtc(data, new DateTime(2023, 7, 21, 8, 2, 4, DateTimeKind.Utc));
                File.WriteAllBytes(Path.Combine(source, "empty.bin"), new byte[0]);
                Assert.AreEqual(bytes.LongLength, StorageTree.Measure(source));
                long progress = 0;
                int reports = 0;
                StorageTree.CopyAndVerify(source, stage, count => { reports++; progress += count; });
                Assert.AreEqual(bytes.LongLength, progress);
                Assert.IsTrue(reports > 1);
                string replica = Path.Combine(stage, "嵌套 空格", "TextMapEN.json");
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(replica));
                Assert.AreEqual(File.GetLastWriteTimeUtc(data), File.GetLastWriteTimeUtc(replica));
                Assert.IsTrue(Directory.Exists(Path.Combine(stage, "嵌套 空格", "empty")));
                Assert.IsTrue(File.Exists(Path.Combine(stage, "empty.bin")));
                StorageTree.DeleteVerified(source, stage);
                Assert.IsFalse(Directory.Exists(source));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(replica));
            });
        }

        [TestMethod]
        public void InterruptedCopyRetainsSourceAndResumesOnlyAnExactPrefix()
        {
            WithFolders((source, stage) =>
            {
                byte[] bytes = new byte[1024 * 1024 + 1];
                new Random(42).NextBytes(bytes);
                string file = Path.Combine(source, "index.bin");
                string replica = Path.Combine(stage, "index.bin");
                File.WriteAllBytes(file, bytes);
                Assert.ThrowsExactly<OperationCanceledException>(() => StorageTree.CopyAndVerify(
                    source, stage, _ => { throw new OperationCanceledException(); }));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(file));
                byte[] prefix = File.ReadAllBytes(replica);
                Assert.IsTrue(prefix.Length > 0 && prefix.Length < bytes.Length);
                prefix[0] ^= 1;
                File.WriteAllBytes(replica, prefix);
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null, resume: true));
                CollectionAssert.AreEqual(prefix, File.ReadAllBytes(replica));
                prefix[0] ^= 1;
                File.WriteAllBytes(replica, prefix);
                long progress = 0;
                StorageTree.CopyAndVerify(source, stage, count => progress += count, resume: true);
                Assert.AreEqual(bytes.LongLength, progress);
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(replica));
                File.SetLastWriteTimeUtc(replica, DateTime.UtcNow.AddDays(-1));
                StorageTree.CopyAndVerify(source, stage, null, resume: true);
                Assert.AreEqual(File.GetLastWriteTimeUtc(file), File.GetLastWriteTimeUtc(replica));
            });
        }

        [TestMethod]
        public void RejectsSameNestedOrOccupiedDestinationsAndUnknownPartialContents()
        {
            WithFolders((source, stage) =>
            {
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, source + "\\", null));
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, Path.Combine(source, "nested"), null));
                Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, source));
                Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, Path.GetDirectoryName(source)));
                Directory.CreateDirectory(stage);
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null));
                string unrelated = Path.Combine(stage, "other.txt");
                File.WriteAllText(unrelated, "keep");
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null, resume: true));
                Assert.Throws<IOException>(() => StorageTree.Verify(source, stage));
                Assert.AreEqual("keep", File.ReadAllText(unrelated));
            });
        }

        [TestMethod]
        public void InterruptedCleanupRequiresEachRemainingOldFileToHaveAnIdenticalCopy()
        {
            WithFolders((source, stage) =>
            {
                string old = Path.Combine(source, "second");
                string other = Path.Combine(source, "first");
                string current = Path.Combine(stage, "second");
                File.WriteAllText(other, "keep");
                File.WriteAllText(old, "abc");
                StorageTree.CopyAndVerify(source, stage, null);
                File.WriteAllText(current, "xyz");
                Assert.Throws<IOException>(() => StorageTree.Verify(source, stage));
                Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, stage));
                Assert.AreEqual("keep", File.ReadAllText(other));
                Assert.AreEqual("abc", File.ReadAllText(old));
                File.WriteAllText(current, "abc");
                using (File.Open(current, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, stage));
                Assert.AreEqual("keep", File.ReadAllText(other));
                File.Delete(other);
                Assert.Throws<IOException>(() => StorageTree.Verify(source, stage));
                StorageTree.DeleteVerified(source, stage);
                Assert.IsFalse(Directory.Exists(source));
                Assert.AreEqual("abc", File.ReadAllText(current));
                Assert.AreEqual("keep", File.ReadAllText(Path.Combine(stage, "first")));
            });
        }

        [TestMethod]
        public void RootAndNestedJunctionsAreNeverTraversed()
        {
            WithFolders((source, stage) =>
            {
                string external = Path.Combine(Path.GetDirectoryName(source), "external");
                Directory.CreateDirectory(external);
                string data = Path.Combine(external, "user.txt");
                File.WriteAllText(data, "keep");
                string link = Path.Combine(source, "redirect");
                DirectoryJunction.Create(link, external);
                try
                {
                    Assert.Throws<IOException>(() => StorageTree.Measure(link));
                    Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null));
                    Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(link, stage, null));
                    Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, external));
                    Assert.AreEqual("keep", File.ReadAllText(data));
                    Assert.IsFalse(Directory.Exists(stage));
                }
                finally { DirectoryJunction.Remove(link, external); }
            });
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLinkW(string link, string target, IntPtr security);

        [TestMethod]
        public void PreflightRejectsReadOnlyLockedAndHardLinkedSourcesBeforeCreatingAnyCopy()
        {
            WithFolders((source, stage) =>
            {
                string file = Path.Combine(source, "data");
                File.WriteAllText(file, "keep");
                var attributes = File.GetAttributes(file);
                File.SetAttributes(file, attributes | FileAttributes.ReadOnly);
                try
                {
                    Assert.Throws<IOException>(() => StorageTree.Measure(source));
                    Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null));
                }
                finally { File.SetAttributes(file, attributes); }

                using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Assert.Throws<IOException>(() => StorageTree.Measure(source));

                string external = Path.Combine(Path.GetDirectoryName(source), "other");
                Assert.IsTrue(CreateHardLinkW(external, file, IntPtr.Zero));
                Assert.Throws<IOException>(() => StorageTree.Measure(source));
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null));
                Assert.IsFalse(Directory.Exists(stage));
                Assert.AreEqual("keep", File.ReadAllText(external));
            });
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
            FileMode mode, uint flags, IntPtr template);

        [TestMethod]
        public void NamedStreamsOnFilesAndFoldersBlockMigrationAndCleanupWithoutDiscardingData()
        {
            foreach (bool directory in new[] { false, true })
            {
                WithFolders((source, stage) =>
                {
                    string file = Path.Combine(source, "data");
                    File.WriteAllText(file, "keep");
                    StorageTree.CopyAndVerify(source, stage, null);
                    string ads = (directory ? source : file) + ":extra";
                    using (var handle = CreateFileW(ads, 0x40000000, FileShare.None, IntPtr.Zero,
                        FileMode.CreateNew, 0, IntPtr.Zero))
                    using (var stream = new FileStream(handle, FileAccess.Write))
                        stream.WriteByte(37);

                    Assert.Throws<IOException>(() => StorageTree.Measure(source));
                    Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null, resume: true));
                    Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, stage));
                    Assert.AreEqual("keep", File.ReadAllText(file));
                    using (var handle = CreateFileW(ads, 0x80000000, FileShare.Read, IntPtr.Zero,
                        FileMode.Open, 0, IntPtr.Zero))
                    using (var stream = new FileStream(handle, FileAccess.Read))
                        Assert.AreEqual(37, stream.ReadByte());
                });
            }
        }

        [TestMethod]
        public void ResumeDoesNotModifyHardLinkedPartialFiles()
        {
            WithFolders((source, stage) =>
            {
                string other = Path.Combine(Path.GetDirectoryName(source), "other");
                string file = Path.Combine(stage, "data");
                Directory.CreateDirectory(stage);
                File.WriteAllText(Path.Combine(source, "data"), "prefix and more");
                File.WriteAllText(other, "prefix");
                Assert.IsTrue(CreateHardLinkW(file, other, IntPtr.Zero));
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null, resume: true));
                Assert.AreEqual("prefix", File.ReadAllText(other));
                Assert.AreEqual("prefix", File.ReadAllText(file));
            });
        }

        private static void WithFolders(Action<string, string> test)
        {
            string root = Path.Combine(Path.GetTempPath(), "GI-Tree-" + Guid.NewGuid().ToString("N"));
            string source = Path.Combine(root, "原始 数据");
            Directory.CreateDirectory(source);
            try { test(source, Path.Combine(root, "迁移 暂存")); }
            finally { RemoveTestFolder(root); }
        }

        private static void RemoveTestFolder(string path)
        {
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos().ToArray())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Unexpected link in test folder: " + entry.FullName);
                if (entry is DirectoryInfo) RemoveTestFolder(entry.FullName);
                else entry.Delete();
            }
            Directory.Delete(path);
        }
    }
}
