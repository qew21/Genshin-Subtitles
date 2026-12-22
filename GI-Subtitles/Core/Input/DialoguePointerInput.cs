using System;
using System.Drawing;
using System.Runtime.InteropServices;
using GI_Subtitles.Common;

namespace GI_Subtitles.Core.Input
{
    // Owned by the overlay's window thread. Observe button transitions without
    // consuming WM_INPUT, changing legacy mouse delivery or hooking the game.
    internal sealed class DialoguePointerInput
    {
        private const int WmInput = 0x00FF;
        private const ushort GenericDesktop = 1, Mouse = 2;
        private const uint InputSink = 0x100, Remove = 1, ReadInput = 0x10000003;
        private const int SwapButton = 23, InsufficientBuffer = 122;
        private static readonly uint RegistrationSize = (uint)Marshal.SizeOf<Registration>();
        private static readonly uint HeaderSize = (uint)Marshal.SizeOf<Header>();
        private static readonly uint PacketSize = (uint)Marshal.SizeOf<MousePacket>();
        private IntPtr _owner;
        private bool _readErrorLogged;
        internal bool IsActive { get; private set; }

        internal bool Start(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) throw new ArgumentException("Expected an overlay window.", nameof(hwnd));
            if (IsActive && _owner == hwnd) return true;
            if (_owner != IntPtr.Zero) Stop();
            if (!TryGetRegistration(out var existing)) return false;
            if (existing.HasValue)
            {
                Logger.Log.Warn("[DialogueOptions] Mouse input already registered in this process. " +
                    "Leaving its owner intact; click confirmation unavailable.");
                return false;
            }
            if (!Register(InputSink, hwnd)) return false;
            _owner = hwnd;
            IsActive = true;
            _readErrorLogged = false;
            return true;
        }

        internal void Stop()
        {
            IsActive = false;
            if (_owner == IntPtr.Zero || !TryGetRegistration(out var current)) return;
            // Only unregister our own device. A different component might have
            // replaced this process-wide registration after we started.
            if (current.HasValue && current.Value.Usage == Mouse && current.Value.Target == _owner &&
                current.Value.Flags == InputSink && !Register(Remove, IntPtr.Zero))
                return;
            _owner = IntPtr.Zero;
        }

        private static bool Register(uint flags, IntPtr target)
        {
            var device = new Registration { Page = GenericDesktop, Usage = Mouse, Flags = flags, Target = target };
            if (RegisterRawInputDevices(ref device, 1, RegistrationSize)) return true;
            Logger.Log.Warn($"[DialogueOptions] RegisterRawInputDevices flags={flags} failed, error={Marshal.GetLastWin32Error()}");
            return false;
        }

        private static bool TryGetRegistration(out Registration? mouse)
        {
            mouse = null;
            var devices = new Registration[8];
            uint count = (uint)devices.Length;
            uint written = GetRegisteredRawInputDevices(devices, ref count, RegistrationSize);
            if (written == uint.MaxValue && Marshal.GetLastWin32Error() == InsufficientBuffer &&
                count > devices.Length)
            {
                devices = new Registration[count];
                written = GetRegisteredRawInputDevices(devices, ref count, RegistrationSize);
            }
            if (written == uint.MaxValue)
            {
                Logger.Log.Warn($"[DialogueOptions] GetRegisteredRawInputDevices failed, error={Marshal.GetLastWin32Error()}");
                return false;
            }
            for (int i = 0; i < written; i++)
            {
                var device = devices[i];
                if (device.Page != GenericDesktop) continue;
                // A page-wide registration (usage 0) can include the mouse.
                if (device.Usage == Mouse || device.Usage == 0)
                {
                    mouse = device;
                    break;
                }
            }
            return true;
        }

        internal bool TryRead(int msg, IntPtr lParam, out Point position,
            out bool down, out bool up, out int timestamp)
        {
            position = default;
            down = up = false;
            timestamp = 0;
            if (msg != WmInput || !IsActive) return false;
            uint size = PacketSize;
            uint bytes = GetRawInputData(lParam, ReadInput, out var packet, ref size, HeaderSize);
            if (bytes == uint.MaxValue)
            {
                int error = Marshal.GetLastWin32Error();
                // Larger packets are unrelated HID devices registered by another component.
                if (!_readErrorLogged && error != InsufficientBuffer)
                {
                    Logger.Log.Warn($"[DialogueOptions] GetRawInputData failed, error={error}");
                    _readErrorLogged = true;
                }
                return false;
            }
            if (bytes < PacketSize || packet.Header.Type != 0 || (packet.ButtonFlags & 0xF) == 0)
                return false;
            if (!DecodePrimaryButton(packet.ButtonFlags, GetSystemMetrics(SwapButton) != 0, out down, out up))
                return false;

            // Keep the queued event's coordinates even when the pointer has
            // already left the button by the time the UI thread runs.
            position = DecodePosition(GetMessagePos());
            timestamp = GetMessageTime();
            return true;
        }

        internal static bool DecodePrimaryButton(ushort flags, bool swapped, out bool down, out bool up)
        {
            down = (flags & (swapped ? 4 : 1)) != 0;
            up = (flags & (swapped ? 8 : 2)) != 0;
            return down || up;
        }

        internal static Point DecodePosition(uint packed) =>
            new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));

        [StructLayout(LayoutKind.Sequential)]
        private struct Registration
        {
            public ushort Page, Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Header
        {
            public uint Type, Size;
            public IntPtr Device, WParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MousePacket
        {
            public Header Header;
            public ushort MovementFlags, Padding, ButtonFlags, ButtonData;
            public uint Buttons;
            public int X, Y;
            public uint Extra;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(ref Registration device, uint count, uint size);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRegisteredRawInputDevices([Out] Registration[] devices, ref uint count, uint size);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(IntPtr input, uint command, out MousePacket packet,
            ref uint size, uint headerSize);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        private static extern uint GetMessagePos();

        [DllImport("user32.dll")]
        private static extern int GetMessageTime();
    }
}
