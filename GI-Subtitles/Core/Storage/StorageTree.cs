using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GI_Subtitles.Core.Storage
{
    // Only physical folders belong here. The caller owns the migration
    // journal, the junctions and the decision to publish a verified tree.
    internal static class StorageTree
    {
        private const int BlockSize = 256 * 1024;
        private const string ZoneStream = ":Zone.Identifier:$DATA";
        private enum FileCheck { Verify, BeforeCleanup, Delete }

        internal static long Measure(string root)
        {
            Snapshot(StoragePaths.Normalize(root), preflight: true, out long bytes);
            return bytes;
        }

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
                using var input = new StoredFile(file.FullName);
                if (existing.ContainsKey(item.Key))
                {
                    // A power loss may leave a short last file. Never append,
                    // truncate or follow a hard link when repairing that file.
                    using var prior = new StoredFile(path, modify: true);
                    priorBuffer ??= new byte[BlockSize];
                    if (prior.Data.Length > input.Data.Length || !MatchesPrefix(prior.Data, input.Data, priorBuffer, buffer) ||
                        (prior.Zone != null && (input.Zone == null || prior.Zone.Length > input.Zone.Length ||
                            !MatchesPrefix(prior.Zone, input.Zone, priorBuffer, buffer))))
                        throw new IOException($"Unexpected file in interrupted migration: {path}");
                    if (prior.Data.Length == input.Data.Length && prior.Zone?.Length == input.Zone?.Length)
                    {
                        SetTimestamp(prior.Data, file.LastWriteTimeUtc, path);
                        copied?.Invoke(checked(input.Data.Length + (input.Zone?.Length ?? 0)));
                        continue;
                    }
                    prior.CheckStreamsUnchanged(path);
                    Unlink(prior.Data.SafeFileHandle, path);
                    input.Data.Position = 0;
                    if (input.Zone != null) input.Zone.Position = 0;
                }

                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                // Write the download origin first. Even an interrupted large
                // file keeps its mark, and no stream is interpreted as text.
                if (input.Zone != null)
                {
                    using var zone = OpenZone(output.SafeFileHandle, path, expectedLength: null, shareDelete: false);
                    CopyBytes(input.Zone, zone, buffer, copied);
                }
                CopyBytes(input.Data, output, buffer, copied);
                SetTimestamp(output, file.LastWriteTimeUtc, path);
            }
            Verify(source, staging);
        }

        private static void CopyBytes(FileStream input, FileStream output, byte[] buffer, Action<long> copied)
        {
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, count);
                copied?.Invoke(count);
            }
            output.Flush(true);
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
                using var copy = new StoredFile(newFile.FullName);
                using var source = new StoredFile(oldFile.FullName, modify: true);
                bool Identical(FileStream a, FileStream b) => a.Length == b.Length && (sha != null
                    ? sha.ComputeHash(a).SequenceEqual(sha.ComputeHash(b))
                    : MatchesPrefix(a, b, left, right));
                if (source.Zone?.Length != copy.Zone?.Length || !Identical(source.Data, copy.Data) ||
                    (source.Zone != null && !Identical(source.Zone, copy.Zone)))
                    throw new IOException($"Game data verification failed: {oldFile.FullName} / {newFile.FullName}");
                if (check == FileCheck.Delete)
                {
                    // Sharing is per stream. A new ADS may have appeared
                    // during a lengthy comparison of the main file.
                    copy.CheckStreamsUnchanged(newFile.FullName);
                    source.CheckStreamsUnchanged(oldFile.FullName);
                    Unlink(source.Data.SafeFileHandle, oldFile.FullName);
                }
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

        private static Dictionary<string, FileSystemInfo> Snapshot(string root, bool preflight = false) =>
            Snapshot(root, preflight, out _);

        private static Dictionary<string, FileSystemInfo> Snapshot(string root, bool preflight, out long bytes)
        {
            bytes = 0;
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
                    else if (preflight)
                    {
                        using var handle = OpenPhysical(entry.FullName, directory: false, modify: true, out var zoneLength);
                        if (zoneLength.HasValue)
                            OpenZone(handle, entry.FullName, zoneLength, shareDelete: true).Dispose();
                        bytes = checked(bytes + ((FileInfo)entry).Length + (zoneLength ?? 0));
                    }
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

        private readonly struct StoredFile : IDisposable
        {
            internal readonly FileStream Data;
            internal readonly FileStream Zone;

            internal StoredFile(string path, bool modify = false)
            {
                Data = Zone = null;
                var handle = OpenPhysical(path, directory: false, modify, out var length);
                try
                {
                    Data = new FileStream(handle, FileAccess.Read);
                    if (length.HasValue) Zone = OpenZone(handle, path, length, shareDelete: modify);
                }
                catch
                {
                    Data?.Dispose();
                    handle.Dispose();
                    throw;
                }
            }

            internal void CheckStreamsUnchanged(string path)
            {
                if (CheckStreams(Data.SafeFileHandle, directory: false, path) != Zone?.Length)
                    throw new IOException($"NTFS streams changed during migration: {path}");
            }

            public void Dispose()
            {
                try { Zone?.Dispose(); }
                finally { Data.Dispose(); }
            }
        }

        // The base handle stays open and denies renames. Only open the known
        // stream on that same physical file. An existing DELETE handle requires
        // FILE_SHARE_DELETE on all streams, including our own read handle.
        private static FileStream OpenZone(SafeFileHandle data, string path, long? expectedLength, bool shareDelete)
        {
            CheckDirectory(new DirectoryInfo(Path.GetDirectoryName(path)));
            const uint read = 0x80000000, write = 0x40000000, openReparsePoint = 0x00200000;
            bool create = !expectedLength.HasValue;
            string name = path + ZoneStream;
            var handle = CreateFileW(name, create ? read | write : read,
                shareDelete ? FileShare.Read | FileShare.Delete : FileShare.Read, IntPtr.Zero,
                create ? FileMode.CreateNew : FileMode.Open, openReparsePoint, IntPtr.Zero);
            try
            {
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var zone) ||
                    !GetFileInformationByHandle(data, out var file)) throw NativeError(name);
                if (zone.Volume != file.Volume || zone.Index != file.Index || file.Links != 1 || zone.Links != 1 ||
                    ((file.Attributes | zone.Attributes) & (FileAttributes.Directory | FileAttributes.ReparsePoint |
                        FileAttributes.Encrypted | FileAttributes.ReadOnly)) != 0)
                    throw new IOException($"Expected an ordinary Zone.Identifier on the same file: {path}");
                var stream = new FileStream(handle, create ? FileAccess.Write : FileAccess.Read);
                if (create || stream.Length == expectedLength.Value) return stream;
                stream.Dispose();
                throw new IOException($"Zone.Identifier length changed during migration: {path}");
            }
            catch { handle.Dispose(); throw; }
        }

        private static SafeFileHandle OpenPhysical(string path, bool directory, bool modify) =>
            OpenPhysical(path, directory, modify, out _);

        private static SafeFileHandle OpenPhysical(string path, bool directory, bool modify, out long? zoneLength)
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
                zoneLength = CheckStreams(handle, directory, path);
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        // FILE_STREAM_INFO names are length-prefixed UTF-16, not NUL terminated.
        // The ordinary-file path reuses a small buffer and never opens a second
        // handle. Two allowed records fit even with 8-byte alignment padding.
        [ThreadStatic] private static byte[] _streamInfo;
        private static readonly byte[] DefaultStream = Encoding.Unicode.GetBytes("::$DATA");

        private static long? CheckStreams(SafeFileHandle handle, bool directory, string path)
        {
            const int fileStreamInfo = 7, endOfFile = 38, moreData = 234, insufficientBuffer = 122;
            const int header = 24;
            byte[] buffer = _streamInfo ??= new byte[160];
            if (directory) Array.Clear(buffer, 0, header);
            if (GetFileInformationByHandleEx(handle, fileStreamInfo, buffer, buffer.Length))
            {
                bool primary = false;
                long? zone = null;
                for (int offset = 0; offset <= buffer.Length - header;)
                {
                    int next = BitConverter.ToInt32(buffer, offset);
                    int size = BitConverter.ToInt32(buffer, offset + 4);
                    long length = BitConverter.ToInt64(buffer, offset + 8);
                    if (directory && next == 0 && size == 0) return null;
                    if (directory || length < 0 || size <= 0 || (size & 1) != 0 ||
                        size > buffer.Length - offset - header) break;
                    if (!primary && buffer.AsSpan(offset + header, size).SequenceEqual(DefaultStream))
                        primary = true;
                    else if (!zone.HasValue && size == ZoneStream.Length * 2 &&
                        string.Equals(Encoding.Unicode.GetString(buffer, offset + header, size),
                            ZoneStream, StringComparison.OrdinalIgnoreCase))
                        zone = length;
                    else break;
                    if (next == 0 && primary) return zone;
                    if (next < header + size || (next & 7) != 0 || next > buffer.Length - offset) break;
                    offset += next;
                }
            }
            else
            {
                int error = Marshal.GetLastWin32Error();
                if (directory && error == endOfFile) return null;
                if (error != moreData && error != insufficientBuffer) throw NativeError(path);
            }
            throw new IOException($"Unsupported NTFS data stream on {path}. Only file Zone.Identifier streams can be moved. " +
                "Back up this item with all its streams and move it outside the game folder before retrying.");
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
            [FieldOffset(28)] public uint Volume;
            [FieldOffset(40)] public uint Links;
            [FieldOffset(44)] public ulong Index;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateDirectoryW(string path, IntPtr security);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
            FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, [Out] byte[] info, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileTime(SafeFileHandle file, IntPtr created, IntPtr accessed, ref long written);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] data, int length);
    }
}
