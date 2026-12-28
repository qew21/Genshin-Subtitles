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

        private const string Zone = ":Zone.Identifier";

        private static FileStream OpenStream(string path, FileMode mode, FileAccess access)
        {
            var handle = CreateFileW(path, access == FileAccess.Read ? 0x80000000u : 0x40000000u,
                FileShare.None, IntPtr.Zero, mode, 0, IntPtr.Zero);
            if (handle.IsInvalid) throw new IOException($"Cannot open {path}, error {Marshal.GetLastWin32Error()}");
            try { return new FileStream(handle, access); }
            catch { handle.Dispose(); throw; }
        }

        private static void WriteStream(string path, byte[] bytes)
        {
            using (var output = OpenStream(path, FileMode.Create, FileAccess.Write))
                output.Write(bytes, 0, bytes.Length);
        }

        private static byte[] ReadStream(string path)
        {
            using (var input = OpenStream(path, FileMode.Open, FileAccess.Read))
            using (var result = new MemoryStream())
            {
                input.CopyTo(result);
                return result.ToArray();
            }
        }

        [TestMethod]
        [DataRow(129)]
        [DataRow(0)]
        public void DownloadedPackPreservesItsZoneBytesAndTimestampThroughCleanup(int length)
        {
            WithFolders((source, stage) =>
            {
                string file = Path.Combine(source, "TextMapEN.json");
                string copy = Path.Combine(stage, "TextMapEN.json");
                File.WriteAllText(file, "language data");
                var zone = new byte[length];
                new Random(19).NextBytes(zone);
                WriteStream(file + Zone, zone);
                File.SetLastWriteTimeUtc(file, new DateTime(2023, 7, 21, 8, 2, 4, DateTimeKind.Utc));
                long total = new FileInfo(file).Length + zone.LongLength;
                Assert.AreEqual(total, StorageTree.Measure(source));
                foreach (bool resume in new[] { false, true })
                {
                    long progress = 0;
                    StorageTree.CopyAndVerify(source, stage, count => progress += count, resume);
                    Assert.AreEqual(total, progress);
                    Assert.AreEqual(total, StorageTree.Measure(stage));
                    CollectionAssert.AreEqual(zone, ReadStream(copy + Zone));
                    Assert.AreEqual(File.GetLastWriteTimeUtc(file), File.GetLastWriteTimeUtc(copy));
                }
                StorageTree.DeleteVerified(source, stage);
                Assert.IsFalse(Directory.Exists(source));
                Assert.AreEqual("language data", File.ReadAllText(copy));
                CollectionAssert.AreEqual(zone, ReadStream(copy + Zone));
            });
        }

        [TestMethod]
        public void InterruptedZoneResumesOnlyAnExactPrefix()
        {
            WithFolders((source, stage) =>
            {
                string file = Path.Combine(source, "download");
                string copy = Path.Combine(stage, "download");
                File.WriteAllText(file, "pack");
                var zone = new byte[512 * 1024 + 13];
                new Random(45).NextBytes(zone);
                WriteStream(file + Zone, zone);
                Assert.ThrowsExactly<OperationCanceledException>(() => StorageTree.CopyAndVerify(
                    source, stage, _ => { throw new OperationCanceledException(); }));
                byte[] prefix = ReadStream(copy + Zone);
                Assert.IsTrue(prefix.Length > 0 && prefix.Length < zone.Length);
                prefix[0] ^= 1;
                WriteStream(copy + Zone, prefix);
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null, resume: true));
                CollectionAssert.AreEqual(prefix, ReadStream(copy + Zone));
                CollectionAssert.AreEqual(zone, ReadStream(file + Zone));
                prefix[0] ^= 1;
                WriteStream(copy + Zone, prefix);
                long progress = 0;
                StorageTree.CopyAndVerify(source, stage, n => progress += n, resume: true);
                Assert.AreEqual(StorageTree.Measure(source), progress);
                Assert.AreEqual("pack", File.ReadAllText(copy));
                CollectionAssert.AreEqual(zone, ReadStream(copy + Zone));
            });
        }

        [TestMethod]
        [DataRow(3)]
        [DataRow(4)]
        public void ChangedOrLongerZoneCannotBeOverwrittenOrAuthorizeCleanup(int length)
        {
            WithFolders((source, stage) =>
            {
                string file = Path.Combine(source, "download");
                string copy = Path.Combine(stage, "download");
                File.WriteAllText(file, "pack");
                File.WriteAllText(Path.Combine(source, "another"), "keep");
                byte[] original = { 1, 2, 3 };
                WriteStream(file + Zone, original);
                StorageTree.CopyAndVerify(source, stage, null);
                byte[] changed = length == 3 ? new byte[] { 1, 2, 4 } : new byte[] { 1, 2, 3, 4 };
                WriteStream(copy + Zone, changed);
                File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(file));
                Assert.Throws<IOException>(() => StorageTree.Verify(source, stage));
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null, resume: true));
                Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, stage));
                Assert.AreEqual("keep", File.ReadAllText(Path.Combine(source, "another")));
                CollectionAssert.AreEqual(original, ReadStream(file + Zone));
                CollectionAssert.AreEqual(changed, ReadStream(copy + Zone));
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void AnEmptyZoneIsDistinctFromAMissingStream(bool onSource)
        {
            WithFolders((source, stage) =>
            {
                string file = Path.Combine(source, "download");
                string copy = Path.Combine(stage, "download");
                Directory.CreateDirectory(stage);
                File.WriteAllText(file, "data");
                File.WriteAllText(copy, "data");
                WriteStream((onSource ? file : copy) + Zone, Array.Empty<byte>());
                Assert.Throws<IOException>(() => StorageTree.Verify(source, stage));
                Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, stage));
                if (onSource) StorageTree.CopyAndVerify(source, stage, null, resume: true);
                else Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null, resume: true));
                Assert.AreEqual(0, ReadStream(copy + Zone).Length);
                Assert.AreEqual("data", File.ReadAllText(file));
            });
        }

        [TestMethod]
        public void LockedZoneBlocksPreflightAndCleanupUntilReleased()
        {
            WithFolders((source, stage) =>
            {
                string file = Path.Combine(source, "pack");
                string copy = Path.Combine(stage, "pack");
                File.WriteAllText(file, "data");
                WriteStream(file + Zone, new byte[] { 42 });
                using (OpenStream(file + Zone, FileMode.Open, FileAccess.Read))
                {
                    Assert.Throws<IOException>(() => StorageTree.Measure(source));
                    Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null));
                    Assert.IsFalse(Directory.Exists(stage));
                }
                StorageTree.CopyAndVerify(source, stage, null);
                using (OpenStream(copy + Zone, FileMode.Open, FileAccess.Read))
                {
                    Assert.Throws<IOException>(() => StorageTree.Verify(source, stage));
                    Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, stage));
                }
                Assert.AreEqual(42, ReadStream(file + Zone)[0]);
                StorageTree.DeleteVerified(source, stage);
                Assert.AreEqual(42, ReadStream(copy + Zone)[0]);
            });
        }

        [TestMethod]
        [DataRow(false, ":extra")]
        [DataRow(false, ":Zone.IdentifieX")]
        [DataRow(true, ":extra")]
        [DataRow(true, Zone)]
        public void UnknownStreamsOnFilesAndAllDirectoryStreamsBlockMigrationWithoutDiscardingData(bool directory, string suffix)
        {
            WithFolders((source, stage) =>
            {
                string file = Path.Combine(source, "data");
                File.WriteAllText(file, "keep");
                StorageTree.CopyAndVerify(source, stage, null);
                string ads = (directory ? source : file) + suffix;
                WriteStream(ads, new byte[] { 37 });
                Assert.Throws<IOException>(() => StorageTree.Measure(source));
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null, resume: true));
                Assert.Throws<IOException>(() => StorageTree.DeleteVerified(source, stage));
                Assert.AreEqual("keep", File.ReadAllText(file));
                Assert.AreEqual(37, ReadStream(ads)[0]);
            });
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
                WriteStream(other + Zone, new byte[] { 19 });
                Assert.IsTrue(CreateHardLinkW(file, other, IntPtr.Zero));
                Assert.Throws<IOException>(() => StorageTree.CopyAndVerify(source, stage, null, resume: true));
                Assert.AreEqual("prefix", File.ReadAllText(other));
                Assert.AreEqual("prefix", File.ReadAllText(file));
                Assert.AreEqual(19, ReadStream(other + Zone)[0]);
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
