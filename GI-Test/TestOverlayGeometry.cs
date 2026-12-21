using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using GI_Subtitles.Core.Overlay;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rectangle = System.Drawing.Rectangle;

namespace GI_Test
{
    [TestClass]
    public class TestOverlayGeometry
    {
        [STATestMethod]
        public void SelectionWindowMapsBothCornersBeforeClosing()
        {
            var window = new Screenshot.RegionSelectionWindow
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                ShowActivated = false, ShowInTaskbar = false, IsHitTestVisible = false,
                AllowsTransparency = true, Opacity = 0
            };
            try
            {
                var background = (System.Windows.Controls.Image)window.FindName("BackgroundImage");
                background.Source = new System.Windows.Media.Imaging.WriteableBitmap(320, 180, 96, 96, PixelFormats.Bgra32, null);
                var desktop = new Rectangle(-5760, -740, 7680, 1820);
                var hwnd = new WindowInteropHelper(window).EnsureHandle();
                Assert.IsTrue(OverlayGeometry.FitWindow(hwnd, desktop));
                window.Show();
                window.UpdateLayout();
                Assert.AreEqual(window.ActualWidth, background.ActualWidth, 0.1);
                Assert.AreEqual(window.ActualHeight, background.ActualHeight, 0.1);
                foreach (var pixels in new[] { new Rect(-1150, -500, 350, 149), new Rect(373, 906, 1066, 151),
                    new Rect(-20, 15, 100, 80) })
                {
                    var local = new Rect(window.PointFromScreen(pixels.TopLeft), window.PointFromScreen(pixels.BottomRight));
                    Assert.AreEqual(pixels, window.ToScreenPixels(local));
                }
            }
            finally { window.Close(); }
        }

        [STATestMethod]
        public void RefitTransparentWindow_AfterDesktopChanges_CoversPhysicalBounds()
        {
            var window = CreateWindow(new Canvas());
            try
            {
                var hwnd = new WindowInteropHelper(window).EnsureHandle();
                var initial = new Rectangle(-5760, 0, 7680, 1820);
                Assert.IsTrue(OverlayGeometry.FitWindow(hwnd, initial));
                window.Show();
                window.UpdateLayout();
                var canvas = (Canvas)window.Content;
                AssertPixel(canvas, new Point(canvas.ActualWidth, canvas.ActualHeight), initial.Right, initial.Bottom);
                var display = OverlayGeometry.ToCanvas(canvas, new OverlayRect(373, 906, 1066, 151));
                Assert.IsTrue(new Rect(canvas.RenderSize).Contains(display));
                foreach (var desktop in new[] {
                    new Rectangle(-5760, 0, 4820, 1820), // reported broken window
                    initial,
                    new Rectangle(-640, -480, 2560, 1560),
                    new Rectangle(0, 0, 1920, 1080) })
                {
                    Assert.IsTrue(OverlayGeometry.FitWindow(hwnd, desktop));
                    window.UpdateLayout();
                    Assert.IsTrue(Screenshot.DesktopWindow.GetWindowRect(hwnd, out var actual));
                    Assert.AreEqual(desktop, actual.Rectangle);
                    AssertPixel(canvas, new Point(), desktop.Left, desktop.Top);
                    AssertPixel(canvas, new Point(canvas.ActualWidth, canvas.ActualHeight), desktop.Right, desktop.Bottom);
                }
            }
            finally { window.Close(); }
        }

        [STATestMethod]
        public void SubtitlePreviewDragAndDebug_RoundTripAcrossMixedScaleDesktop()
        {
            var canvas = new Canvas();
            var window = CreateWindow(canvas);
            try
            {
                window.Show();
                var screens = new[] { new OverlayRect(-5760, -740, 5760, 1820), new OverlayRect(0, 0, 1920, 1080) };
                var display = new OverlayRect(373, 906, 1066, 151);
                var target = HintScreenSelection.Select(screens, 0, new[] { display });
                foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
                {
                    // Simulate changes in the host visual's device transform.
                    canvas.RenderTransform = new MatrixTransform(scale, 0, 0, scale, -5760, -740);
                    window.UpdateLayout();
                    foreach (var region in new[] { display, new OverlayRect(372, 756, 1136, 177),
                        new OverlayRect(-1200, -520, 900, 150), new OverlayRect(-150, 50, 300, 100) })
                    {
                        Rect rect = OverlayGeometry.ToCanvas(canvas, region);
                        AssertPixel(canvas, rect.TopLeft, region.X, region.Y);
                        AssertPixel(canvas, rect.BottomRight, region.X + region.Width, region.Y + region.Height);
                    }
                    Rect screen = OverlayGeometry.ToCanvas(canvas, target);
                    foreach (int height in new[] { 36, 180 })
                    {
                        Point anchor = OverlayGeometry.DebugAnchor(screen, height);
                        Assert.IsTrue(screen.Contains(new Rect(anchor, new Size(350, height))));
                        Point pixel = canvas.PointToScreen(anchor);
                        Assert.IsTrue(pixel.X > 0 && pixel.X < 1920 && pixel.Y > 0 && pixel.Y < 1080);
                    }
                }
            }
            finally { window.Close(); }
        }

        private static Window CreateWindow(Canvas canvas) => new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, IsHitTestVisible = false,
            Width = 300, Height = 200, Content = canvas
        };

        private static void AssertPixel(Canvas canvas, Point point, int x, int y)
        {
            Point actual = canvas.PointToScreen(point);
            Assert.AreEqual((double)x, actual.X, 1);
            Assert.AreEqual((double)y, actual.Y, 1);
        }
    }
}
