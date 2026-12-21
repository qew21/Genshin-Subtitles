using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Rectangle = System.Drawing.Rectangle;

[assembly: InternalsVisibleTo("GI-Subtitles")]
[assembly: InternalsVisibleTo("GI-Test")]

namespace Screenshot
{
    internal static class DesktopWindow
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Bounds
        {
            public int Left, Top, Right, Bottom;
            public Rectangle Rectangle => System.Drawing.Rectangle.FromLTRB(Left, Top, Right, Bottom);
        }

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool GetWindowRect(IntPtr hwnd, out Bounds bounds);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y,
            int width, int height, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public System.Drawing.Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
        }

        // PerMonitorV2: keep the HWND in desktop pixels, including negative origins.
        // WPF can adjust the proposed bounds during a monitor DPI transition.
        internal static bool FitWindow(IntPtr hwnd, Rectangle desktop, Action<string> warn)
        {
            if (desktop.Width <= 0 || desktop.Height <= 0)
            {
                warn($"[Overlay] Invalid desktop bounds {desktop}");
                return false;
            }

            // The default tracking limit can be smaller than the physical desktop.
            // Override it only while synchronously sizing this borderless window.
            IntPtr AllowDesktopSize(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                const int wmGetMinMaxInfo = 0x24;
                if (message == wmGetMinMaxInfo)
                {
                    var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                    info.MaxTrackSize = new System.Drawing.Point(
                        Math.Max(info.MaxTrackSize.X, desktop.Width),
                        Math.Max(info.MaxTrackSize.Y, desktop.Height));
                    Marshal.StructureToPtr(info, lParam, false);
                    // Let WPF cache the expanded layout limit as well.
                }
                return IntPtr.Zero;
            }

            if (GetWindowRect(hwnd, out Bounds actual) && actual.Rectangle == desktop) return true;
            var source = HwndSource.FromHwnd(hwnd);
            if (source == null)
            {
                warn($"[Overlay] Missing window source hwnd={hwnd}");
                return false;
            }
            const uint noZOrder = 0x4, noActivate = 0x10;
            source.AddHook(AllowDesktopSize);
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (!SetWindowPos(hwnd, IntPtr.Zero, desktop.Left, desktop.Top,
                        desktop.Width, desktop.Height, noZOrder | noActivate) || !GetWindowRect(hwnd, out actual))
                    {
                        warn($"[Overlay] Window placement failed win32Error={Marshal.GetLastWin32Error()} expected={desktop}");
                        return false;
                    }
                    if (actual.Rectangle == desktop) return true;
                }
                warn($"[Overlay] Window coverage mismatch expected={desktop} actual={actual.Rectangle}");
                return false;
            }
            finally { source.RemoveHook(AllowDesktopSize); }
        }
    }
}
