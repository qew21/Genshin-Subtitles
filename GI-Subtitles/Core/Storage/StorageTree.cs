using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace GI_Subtitles.Core.Storage
{
    // Only physical folders belong here. The caller owns the migration
    // journal, the junctions and the decision to publish a verified tree.
    internal static class StorageTree
    {
        private const int BlockSize = 256 * 1024;
        private enum FileCheck { Verify, BeforeCleanup, Delete }

        internal static long Measure(string root) =>
            Snapshot(StoragePaths.Normalize(root), preflight: true).Values.OfType<FileInfo>().Sum(file => file.Length);

        internal static void CopyAndVerify(string source, string staging, Action<long> copied, bool resume = false)
        {
            ValidatePair(ref source, ref staging);
            var original = Snapshot(source, preflight: true);
            Dictionary<string, FileSystemInfo> existing;
            if (resume && Directory.Exists(staging))
            {
                existing = Snapshot(staging);
                CheckLayout(existing, original);
            }
            else
            {
                CreateNewDirectory(staging);
                existing = new Dictionary<string, FileSystemInfo>();
            }

            foreach (var item in original.Where(p => p.Value is DirectoryInfo).OrderBy(p => p.Key.Length))
            {
                if (!existing.ContainsKey(item.Key)) CreateNewDirectory(Path.Combine(staging, item.Key));
            }

            var buffer = new byte[BlockSize];
            byte[] priorBuffer = null;
            foreach (var item in original.Where(p => p.Value is FileInfo))
            {
                string path = Path.Combine(staging, item.Key);
                var file = (FileInfo)item.Value;
                CheckDirectory(file.Directory);
                CheckDirectory(new DirectoryInfo(Path.GetDirectoryName(path)));
                using var input = OpenPhysicalFile(file.FullName);
                if (existing.ContainsKey(item.Key))
                {
                    // A power loss may leave a short last file. Never append,
                    // truncate or follow a hard link when repairing that file.
                    using var prior = OpenPhysicalFile(path, modify: true);
                    if (prior.Length > input.Length || !MatchesPrefix(prior, input, priorBuffer ??= new byte[BlockSize], buffer))
                        throw new IOException($"Unexpected file in interrupted migration: {path}");
                    if (prior.Length == input.Length)
                    {
                        SetTimestamp(prior, file.LastWriteTimeUtc, path);
                        copied?.Invoke(input.Length);
                        continue;
                    }
                    Unlink(prior.SafeFileHandle, path);
                    input.Position = 0;
                }

                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, count);
                    copied?.Invoke(count);
                }
                output.Flush(true);
                SetTimestamp(output, file.LastWriteTimeUtc, path);
            }
            Verify(source, staging);
        }

        internal static void Verify(string source, string copy)
        {
            ValidatePair(ref source, ref copy);
            var original = Snapshot(source);
            var replica = Snapshot(copy);
            CheckLayout(replica, original);
            CheckLayout(original, replica);
            CompareFiles(original, replica, FileCheck.Verify);
        }

        internal static void DeleteVerified(string obsolete, string current)
        {
            ValidatePair(ref obsolete, ref current);
            var previous = Snapshot(obsolete);
            var replica = Snapshot(current);
            // Cleanup itself is resumable. A subset is valid, but an unknown
            // or modified old entry must stop the operation before deletion.
            CheckLayout(previous, replica);
            CompareFiles(previous, replica, FileCheck.BeforeCleanup);
            CompareFiles(previous, replica, FileCheck.Delete);
            foreach (var item in previous.Where(p => p.Value is DirectoryInfo).OrderByDescending(p => p.Key.Length))
                RemoveEmptyDirectory((DirectoryInfo)item.Value, (DirectoryInfo)replica[item.Key]);
            RemoveEmptyDirectory(new DirectoryInfo(obsolete), new DirectoryInfo(current));
        }

        private static void RemoveEmptyDirectory(DirectoryInfo directory, DirectoryInfo replacement)
        {
            CheckDirectory(directory);
            CheckDirectory(replacement);
            using var keep = OpenPhysical(replacement.FullName, directory: true, modify: false);
            using var handle = OpenPhysical(directory.FullName, directory: true, modify: true);
            // FileDispositionInfo on a directory fails if anything remains.
            Unlink(handle, directory.FullName);
        }

        private static void CompareFiles(Dictionary<string, FileSystemInfo> original,
            Dictionary<string, FileSystemInfo> replica, FileCheck check)
        {
            // Publication requires SHA-256. Cleanup and partial recovery only
            // need exact equality, so compare blocks without hashing again.
            using var sha = check == FileCheck.Verify ? new SHA256Cng() : null;
            var left = sha == null ? new byte[BlockSize] : null;
            var right = sha == null ? new byte[BlockSize] : null;
            foreach (var item in original)
            {
                if (!(item.Value is FileInfo oldFile)) continue;
                var newFile = (FileInfo)replica[item.Key];
                if (check == FileCheck.Delete)
                {
                    CheckDirectory(oldFile.Directory);
                    CheckDirectory(newFile.Directory);
                }
                // Lock the surviving file against writes/removal until the old
                // one is deleted. Compare and unlink through the same old handle.
                using var copy = OpenPhysicalFile(newFile.FullName);
                using var source = OpenPhysicalFile(oldFile.FullName, modify: true);
                bool identical = source.Length == copy.Length && (sha != null
                    ? sha.ComputeHash(source).SequenceEqual(sha.ComputeHash(copy))
                    : MatchesPrefix(source, copy, left, right));
                if (!identical)
                    throw new IOException($"Game data verification failed: {oldFile.FullName} / {newFile.FullName}");
                if (check == FileCheck.Delete) Unlink(source.SafeFileHandle, oldFile.FullName);
            }
        }

        private static bool MatchesPrefix(FileStream prefix, FileStream source, byte[] left, byte[] right)
        {
            long remaining = prefix.Length;
            while (remaining > 0)
            {
                int count = (int)Math.Min(left.Length, remaining);
                if (prefix.Read(left, 0, count) != count || source.Read(right, 0, count) != count ||
                    !left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
                remaining -= count;
            }
            return true;
        }

        private static void CheckLayout(Dictionary<string, FileSystemInfo> subset, Dictionary<string, FileSystemInfo> full)
        {
            foreach (var pair in subset)
            {
                if (!full.TryGetValue(pair.Key, out var other) || other.GetType() != pair.Value.GetType())
                    throw new IOException($"Missing or incompatible counterpart for {pair.Value.FullName}");
            }
        }

        private static Dictionary<string, FileSystemInfo> Snapshot(string root, bool preflight = false)
        {
            var entries = new Dictionary<string, FileSystemInfo>(StringComparer.Ordinal);
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(root));
            while (pending.Count != 0)
            {
                var folder = pending.Pop();
                CheckDirectory(folder);
                // Test delete access without changing anything, including for
                // empty folders. Do this before the caller journals a move.
                OpenPhysical(folder.FullName, directory: true, modify: preflight).Dispose();
                foreach (var entry in folder.EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException($"Cannot migrate a link or reparse point: {entry.FullName}");
                    entries.Add(entry.FullName.Substring(root.Length + 1), entry);
                    if (entry is DirectoryInfo subfolder) pending.Push(subfolder);
                    else if (preflight) OpenPhysical(entry.FullName, directory: false, modify: true).Dispose();
                }
            }
            return entries;
        }

        private static void ValidatePair(ref string first, ref string second)
        {
            first = StoragePaths.Normalize(first);
            second = StoragePaths.Normalize(second);
            StoragePaths.RequireSeparate(first, second);
        }

        private static void CheckDirectory(DirectoryInfo directory) => StoragePaths.Physical(directory.FullName);

        private static void CreateNewDirectory(string path)
        {
            CheckDirectory(new DirectoryInfo(Path.GetDirectoryName(path)));
            if (!CreateDirectoryW(path, IntPtr.Zero)) throw NativeError(path);
        }

        private static FileStream OpenPhysicalFile(string path, bool modify = false)
        {
            var handle = OpenPhysical(path, directory: false, modify: modify);
            try { return new FileStream(handle, FileAccess.Read); }
            catch { handle.Dispose(); throw; }
        }

        private static SafeFileHandle OpenPhysical(string path, bool directory, bool modify)
        {
            const uint read = 0x80000000, delete = 0x10000, setTime = 0x100;
            const uint openReparsePoint = 0x00200000, backupSemantics = 0x02000000;
            uint access = read;
            if (modify) access |= directory ? delete : delete | setTime;
            var handle = CreateFileW(path, access, FileShare.Read, IntPtr.Zero, FileMode.Open,
                directory ? openReparsePoint | backupSemantics : openReparsePoint, IntPtr.Zero);
            try
            {
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) throw NativeError(path);
                if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) !=
                    (directory ? FileAttributes.Directory : 0) || (!directory && info.Links != 1))
                    throw new IOException($"Cannot move a hard link, reparse point or unexpected entry: {path}");
                if ((info.Attributes & (FileAttributes.ReadOnly | FileAttributes.Encrypted)) != 0)
                    throw new IOException($"Cannot move a read-only or encrypted item: {path}");
                CheckStreams(handle, directory, path);
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        // A normal NTFS file has one unnamed ::$DATA stream; a normal
        // directory has none. A byte copy cannot preserve named streams.
        private static void CheckStreams(SafeFileHandle handle, bool directory, string path)
        {
            const int fileStreamInfo = 7, endOfFile = 38, moreData = 234, insufficientBuffer = 122;
            var stream = new StreamInfo();
            if (GetFileInformationByHandleEx(handle, fileStreamInfo, ref stream, StreamInfo.Size))
            {
                if (stream.NextOffset == 0 && stream.NameBytes == (directory ? 0 : "::$DATA".Length * 2))
                    return;
            }
            else
            {
                int error = Marshal.GetLastWin32Error();
                if (directory && error == endOfFile) return;
                if (error != moreData && error != insufficientBuffer) throw NativeError(path);
            }
            throw new IOException($"Cannot safely move an item with additional NTFS data streams: {path}");
        }

        private static void SetTimestamp(FileStream file, DateTime utc, string path)
        {
            long time = utc.ToFileTimeUtc();
            if (!SetFileTime(file.SafeFileHandle, IntPtr.Zero, IntPtr.Zero, ref time)) throw NativeError(path);
        }

        private static void Unlink(SafeFileHandle file, string path)
        {
            const int disposition = 4;
            if (!SetFileInformationByHandle(file, disposition, new byte[] { 1 }, 1))
                throw NativeError(path);
        }

        private static IOException NativeError(string path) =>
            new IOException($"Storage operation failed for {path}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");

        [StructLayout(LayoutKind.Explicit, Size = 52)]
        private struct FileInformation
        {
            [FieldOffset(0)] public FileAttributes Attributes;
            [FieldOffset(40)] public uint Links;
        }

        [StructLayout(LayoutKind.Explicit, Size = StreamInfo.Size)]
        private struct StreamInfo
        {
            public const int Size = 128;
            [FieldOffset(0)] public uint NextOffset;
            [FieldOffset(4)] public uint NameBytes;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateDirectoryW(string path, IntPtr security);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
            FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, ref StreamInfo info, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileTime(SafeFileHandle file, IntPtr created, IntPtr accessed, ref long written);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] data, int length);
    }
}
