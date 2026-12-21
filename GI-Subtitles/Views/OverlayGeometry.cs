using System;
using System.Windows;
using System.Windows.Media;
using GI_Subtitles.Core.Overlay;
using Rectangle = System.Drawing.Rectangle;

namespace GI_Subtitles.Views
{
    internal static class OverlayGeometry
    {
        internal static bool FitWindow(IntPtr hwnd, Rectangle desktop)
        {
            return Screenshot.DesktopWindow.FitWindow(hwnd, desktop, message => Logger.Log.Warn(message));
        }

        internal static Point DebugAnchor(Rect screen, double height)
        {
            const double horizontalMargin = 8, bottomMargin = 5;
            return new Point(screen.Left + horizontalMargin, Math.Max(screen.Top, screen.Bottom - height - bottomMargin));
        }

        // A single visual has one device transform even when it spans different DPIs.
        // Use the inverse of the PointToScreen path used by dragging and OCR masking.
        internal static Rect ToCanvas(Visual canvas, OverlayRect pixels)
        {
            var start = canvas.PointFromScreen(new Point(pixels.X, pixels.Y));
            var end = canvas.PointFromScreen(new Point((double)pixels.X + pixels.Width, (double)pixels.Y + pixels.Height));
            return new Rect(start, end);
        }
    }
}
