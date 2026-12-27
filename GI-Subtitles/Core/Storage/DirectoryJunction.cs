using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GI_Subtitles.Core.Storage
{
    // NTFS mount-point junctions work in user-writable directories without
    // Developer Mode or a separate elevated helper. Never follow the last
    // path component when inspecting or removing a mapping.
    internal static class DirectoryJunction
    {
        private const uint OpenReparseDirectory = 0x00200000 | 0x02000000;
        private const uint ReadAttributes = 0x80;
        private const uint Delete = 0x10000;
        private const uint GenericWrite = 0x40000000;
        private const uint MountPoint = 0xA0000003;
        private const uint SetReparsePoint = 0x000900A4;
        private const uint GetReparsePoint = 0x000900A8;
        private const int MaxReparseBytes = 16 * 1024;
        private const string NtPrefix = @"\??\";
        private static readonly Encoding Utf16 = new UnicodeEncoding(false, false, true);

        internal static string ReadTarget(string path)
        {
            path = FullPath(path);
            using var handle = Open(path, ReadAttributes, FileShare.ReadWrite | FileShare.Delete, allowMissing: true);
            return handle == null ? null : ReadTarget(handle, path);
        }

        // A live download spans awaits. Keep its real directory in place and
        // allow normal reads/writes, but do not share delete/rename access.
        internal static IDisposable HoldDirectory(string path)
        {
            // Attribute-only handles do not participate in Windows sharing checks.
            const uint listDirectory = 1;
            var handle = Open(path, ReadAttributes | listDirectory, FileShare.ReadWrite);
            try
            {
                if (ReadTarget(handle, path) != null)
                    throw new IOException($"Expected an ordinary directory: {path}");
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        internal static void Create(string path, string target)
        {
            path = FullPath(path);
            target = FullPath(target);
            if (ReadTarget(target) != null || !Directory.Exists(target))
                throw new IOException($"Expected an existing ordinary target directory: {target}");
            if (path.Equals(target, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(target.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Cannot link a directory to itself or its ancestor: {path} -> {target}");

            var data = MountPointData(target);
            // Publish by a single, no-replace rename. A crash before this point
            // must not leave an ordinary empty directory at the game's path.
            string temporary = Path.Combine(Path.GetDirectoryName(path), ".junction-" + Guid.NewGuid().ToString("N"));
            if (!CreateDirectoryW(temporary, IntPtr.Zero)) throw LastError(temporary);
            using var handle = Open(temporary, GenericWrite | ReadAttributes | Delete, FileShare.None);
            if (ReadTarget(handle, temporary) != null)
                throw new IOException($"Unexpected reparse point at {temporary}");
            try
            {
                if (!DeviceIoControl(handle, SetReparsePoint, data, data.Length, null, 0, out _, IntPtr.Zero))
                    throw LastError(temporary);
                Verify(handle, temporary, target);
                // FILE_RENAME_INFO: ReplaceIfExists = false, RootDirectory = NULL,
                // then the byte count and the variable-length UTF-16 file name.
                int offset = IntPtr.Size * 2;
                byte[] name = Utf16.GetBytes(path);
                byte[] rename = new byte[offset + sizeof(int) + name.Length + 2];
                BitConverter.GetBytes(name.Length).CopyTo(rename, offset);
                name.CopyTo(rename, offset + sizeof(int));
                if (!SetFileInformationByHandle(handle, FileRenameInfo, rename, rename.Length))
                    throw LastError(path);
            }
            catch (Exception failure)
            {
                try { Unlink(handle, temporary); }
                catch (IOException cleanup)
                {
                    throw new IOException($"Could not remove temporary junction: {temporary}",
                        new AggregateException(failure, cleanup));
                }
                throw;
            }
        }

        internal static void Remove(string path, string expectedTarget)
        {
            path = FullPath(path);
            using var handle = Open(path, ReadAttributes | Delete, FileShare.None);
            // Compare and unlink through the very same handle, including when
            // the target drive is offline. No recursive deletion or traversal.
            Verify(handle, path, FullPath(expectedTarget));
            Unlink(handle, path);
        }

        private static void Verify(SafeFileHandle handle, string path, string expectedTarget)
        {
            string actual = ReadTarget(handle, path);
            if (!string.Equals(actual, expectedTarget, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Expected a junction from {path} to {expectedTarget}, found {actual ?? "an ordinary folder"}.");
        }

        private static void Unlink(SafeFileHandle handle, string path)
        {
            // FILE_DISPOSITION_INFO.DeleteFile is a one-byte BOOLEAN.
            if (!SetFileInformationByHandle(handle, FileDispositionInfo, new byte[] { 1 }, 1))
                throw LastError(path);
        }

        private static string FullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || !char.IsLetter(path[0]) ||
                path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
                throw new IOException($"Expected a local absolute directory path: {path}");
            string full = Path.GetFullPath(path);
            return full.Length == 3 ? full : full.TrimEnd('\\');
        }

        private static byte[] MountPointData(string target)
        {
            byte[] substitute = Utf16.GetBytes(NtPrefix + target);
            byte[] display = Utf16.GetBytes(target);
            // REPARSE_DATA_BUFFER header (8), mount-point offsets (8), and two
            // null-terminated strings. Offsets and lengths are measured in bytes.
            int size = 16 + substitute.Length + 2 + display.Length + 2;
            if (size > MaxReparseBytes) throw new PathTooLongException(target);
            var data = new byte[size];
            BitConverter.GetBytes(MountPoint).CopyTo(data, 0);
            BitConverter.GetBytes((ushort)(size - 8)).CopyTo(data, 4);
            BitConverter.GetBytes((ushort)substitute.Length).CopyTo(data, 10);
            BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(data, 12);
            BitConverter.GetBytes((ushort)display.Length).CopyTo(data, 14);
            substitute.CopyTo(data, 16);
            display.CopyTo(data, 16 + substitute.Length + 2);
            return data;
        }

        private static string ReadTarget(SafeFileHandle handle, string path)
        {
            if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out var info, 8))
                throw LastError(path);
            if ((info.Attributes & FileAttributes.Directory) == 0)
                throw new IOException($"Expected a directory: {path}");
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0) return null;
            if (info.Tag != MountPoint) throw new IOException($"Unsupported reparse point at {path}");

            byte[] data = new byte[MaxReparseBytes];
            if (!DeviceIoControl(handle, GetReparsePoint, null, 0, data, data.Length, out int bytes, IntPtr.Zero))
                throw LastError(path);
            int offset = BitConverter.ToUInt16(data, 8);
            int length = BitConverter.ToUInt16(data, 10);
            if (bytes < 16 || BitConverter.ToUInt32(data, 0) != MountPoint ||
                BitConverter.ToUInt16(data, 4) + 8 != bytes || ((offset | length) & 1) != 0 ||
                offset + length > bytes - 16)
                throw new InvalidDataException($"Invalid junction at {path}");

            string substitute = Utf16.GetString(data, 16 + offset, length);
            if (!substitute.StartsWith(NtPrefix, StringComparison.Ordinal))
                throw new InvalidDataException($"Unknown junction target at {path}");
            return FullPath(substitute.Substring(NtPrefix.Length));
        }

        private static SafeFileHandle Open(string path, uint access, FileShare share, bool allowMissing = false)
        {
            var handle = CreateFileW(path, access, share, IntPtr.Zero, FileMode.Open, OpenReparseDirectory, IntPtr.Zero);
            if (!handle.IsInvalid) return handle;
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (allowMissing && (error == 2 || error == 3)) return null;
            throw LastError(path, error);
        }

        private static IOException LastError(string path, int? code = null)
        {
            var error = new Win32Exception(code ?? Marshal.GetLastWin32Error());
            return new IOException($"{path}: {error.Message}", error);
        }

        private const int FileRenameInfo = 3;
        private const int FileDispositionInfo = 4;
        private const int FileAttributeTagInfo = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct AttributeTag
        {
            internal FileAttributes Attributes;
            internal uint Tag;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CreateDirectoryW(string path, IntPtr security);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
            IntPtr security, FileMode mode, uint flags, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input,
            int inputSize, [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass,
            out AttributeTag info, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass,
            byte[] info, int size);
    }
}
