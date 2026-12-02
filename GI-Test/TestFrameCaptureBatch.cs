using System;
using System.Drawing;
using System.Drawing.Imaging;
using GI_Subtitles.Core.Screen;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestFrameCaptureBatch
    {
        private static Bitmap Image(Rectangle bounds, int maxSide, Color color)
        {
            double scale = maxSide == 0 ? 1 : Math.Min(1, maxSide / (double)Math.Max(bounds.Width, bounds.Height));
            var bitmap = new Bitmap(Math.Max(1, (int)Math.Round(bounds.Width * scale)), Math.Max(1, (int)Math.Round(bounds.Height * scale)), PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bitmap)) g.Clear(color);
            return bitmap;
        }

        [TestMethod]
        public void FailedSharedCapture_StillLetsContainedRegionsReadIndependently()
        {
            var shared = new Rectangle(0, 0, 100, 100);
            var region = new Rectangle(10, 10, 20, 20);
            int sharedAttempts = 0;
            int reports = 0;
            using (var batch = new FrameCaptureBatch(
                bounds => new Bitmap(bounds.Width, bounds.Height),
                (bounds, maxSide) =>
                {
                    if (bounds != shared) return new Bitmap(bounds.Width, bounds.Height);
                    sharedAttempts++;
                    throw new InvalidOperationException("Shared capture failed.");
                },
                new[] { shared, region },
                (bounds, error) => reports++))
            {
                Assert.IsFalse(batch.TryPrimeScaled(shared, 100));
                using (var dark = batch.CaptureScaled(region, 20))
                using (var subtitle = batch.Capture(region))
                {
                    Assert.AreEqual(region.Size, dark.Size);
                    Assert.AreEqual(region.Size, subtitle.Size);
                }
                Assert.ThrowsExactly<InvalidOperationException>(() => batch.CaptureScaled(shared, 100));
                Assert.AreEqual(1, sharedAttempts);
                Assert.AreEqual(1, reports);
                Assert.AreEqual(1, batch.CaptureFailures);
            }
        }

        [TestMethod]
        public void SingleSmallRegion_IsDirectWithoutStagingOrCopy()
        {
            var bounds = new Rectangle(20, 30, 200, 80);
            Bitmap acquired = null;
            using (var batch = new FrameCaptureBatch(r => acquired = Image(r, 0, Color.Red), (r, side) => throw new AssertFailedException("Unneeded broad capture"), new[] { bounds }))
            using (Bitmap result = batch.Capture(bounds))
            {
                Assert.AreSame(acquired, result);
                Assert.AreEqual(1, batch.PhysicalCaptures);
                Assert.AreEqual(0, batch.ReusedRequests);
                Assert.AreEqual(16000L, batch.CapturedPixels);
            }
        }

        [TestMethod]
        public void OverlappingRegions_ShareOneFrame_AndCropsSurviveBatchDisposal()
        {
            var a = new Rectangle(0, 0, 100, 50);
            var b = new Rectangle(50, 0, 100, 50);
            int calls = 0;
            Bitmap first, second;
            using (var batch = new FrameCaptureBatch(r => Image(r, 0, ++calls == 1 ? Color.Red : Color.Blue),
                (r, side) => Image(r, side, ++calls == 1 ? Color.Red : Color.Blue), new[] { a, b }))
            {
                first = batch.Capture(a); second = batch.Capture(b);
                Assert.AreEqual(1, calls);
                Assert.AreEqual(7500L, batch.CapturedPixels);
            }
            using (first) using (second)
            {
                Assert.AreEqual(Color.Red.ToArgb(), first.GetPixel(1, 1).ToArgb());
                Assert.AreEqual(first.GetPixel(1, 1), second.GetPixel(1, 1));
            }
        }

        [TestMethod]
        public void BroadProbe_ReusesSnapshotForAnalysisAndFullResolutionPair()
        {
            var screen = new Rectangle(-1920, 0, 1920, 1080);
            var pair = new Rectangle(-1700, 800, 600, 120);
            using (var batch = new FrameCaptureBatch(r => Image(r, 0, Color.Blue), (r, side) => Image(r, side, Color.Red), new[] { pair }))
            {
                batch.PrimeScaled(screen, 1920);
                using (Bitmap dark = batch.CaptureScaled(new Rectangle(-1800, 200, 1500, 500), 960))
                using (Bitmap dialogue = batch.CaptureScaled(screen, 1920))
                using (Bitmap normal = batch.Capture(pair))
                {
                    Assert.AreEqual(1, batch.PhysicalCaptures);
                    Assert.AreEqual(3, batch.ReusedRequests);
                    Assert.AreEqual(Color.Red.ToArgb(), normal.GetPixel(0, 0).ToArgb());
                    Assert.AreEqual(600, normal.Width);
                    Assert.AreEqual(960, dark.Width);
                }
            }
        }

        [TestMethod]
        public void DownscaledFrame_NeverReplacesFullResolutionOcr()
        {
            var screen = new Rectangle(0, 0, 3840, 2160);
            var pair = new Rectangle(100, 1500, 800, 180);
            using (var batch = new FrameCaptureBatch(r => Image(r, 0, Color.Blue), (r, side) => Image(r, side, Color.Red), new[] { pair }))
            {
                batch.PrimeScaled(screen, 1920);
                using (Bitmap result = batch.Capture(pair))
                {
                    Assert.AreEqual(2, batch.PhysicalCaptures);
                    Assert.AreEqual(Color.Blue.ToArgb(), result.GetPixel(0, 0).ToArgb());
                    Assert.AreEqual(800, result.Width);
                }
            }
        }

        [TestMethod]
        public void DistantRegions_DoNotCauseAnExpensiveUnionCapture()
        {
            var a = new Rectangle(0, 0, 100, 50);
            var b = new Rectangle(3000, 1000, 100, 50);
            using (var batch = new FrameCaptureBatch(r => Image(r, 0, Color.Red), (r, side) => throw new AssertFailedException("Unneeded union"), new[] { a, b }))
            using (batch.Capture(a)) using (batch.Capture(b))
                Assert.AreEqual(10000L, batch.CapturedPixels);
        }

        [TestMethod]
        public void MissingOrMalformedFrames_AreVisibleFailures()
        {
            var bounds = new Rectangle(0, 0, 100, 100);
            using (var batch = new FrameCaptureBatch(r => null, (r, s) => new Bitmap(1, 1), new[] { bounds, bounds }))
                Assert.ThrowsExactly<InvalidOperationException>(() => batch.Capture(bounds));
            using (var batch = new FrameCaptureBatch(r => null, (r, s) => null, new[] { bounds }))
                Assert.ThrowsExactly<InvalidOperationException>(() => batch.Capture(bounds));
        }

        [TestMethod]
        public void FullResolutionCrop_PreservesPixelCoordinatesOnNegativeMonitorOrigin()
        {
            var screen = new Rectangle(-400, 50, 400, 200);
            using (var image = Image(screen, 0, Color.Black))
            {
                image.SetPixel(80, 70, Color.Lime);
                image.SetPixel(81, 70, Color.Magenta);
                using (var batch = new FrameCaptureBatch(r => throw new AssertFailedException("Unexpected recapture"),
                    (r, side) => (Bitmap)image.Clone(), new Rectangle[0]))
                {
                    batch.PrimeScaled(screen, 400);
                    using (Bitmap crop = batch.Capture(new Rectangle(-320, 120, 20, 10)))
                    {
                        Assert.AreEqual(Color.Lime.ToArgb(), crop.GetPixel(0, 0).ToArgb());
                        Assert.AreEqual(Color.Magenta.ToArgb(), crop.GetPixel(1, 0).ToArgb());
                    }
                }
            }
        }

        [TestMethod]
        public void ScaledDarkScreenReplay_RetainsDetectionAfterSharedFrameCropping()
        {
            var screen = new Rectangle(0, 0, 3840, 2160);
            var search = new Rectangle(192, 432, 3456, 972);
            using (Bitmap source = Image(screen, 0, Color.Black))
            {
                using (Graphics g = Graphics.FromImage(source))
                using (var font = new Font("Arial", 70, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    g.DrawString("Previously, the witch told the little girl about the flower", font, Brushes.White, 350, 880);
                    g.DrawString("What happened after that, and was her friend rescued?", font, Brushes.White, 450, 1000);
                }
                Func<Rectangle, int, Bitmap> scaled = (r, side) =>
                {
                    using (Bitmap crop = source.Clone(r, PixelFormat.Format24bppRgb))
                    {
                        double factor = Math.Min(1, side / (double)Math.Max(r.Width, r.Height));
                        return new Bitmap(crop, Math.Max(1, (int)Math.Round(r.Width * factor)), Math.Max(1, (int)Math.Round(r.Height * factor)));
                    }
                };
                using (var batch = new FrameCaptureBatch(r => source.Clone(r, PixelFormat.Format24bppRgb), scaled, new Rectangle[0]))
                {
                    batch.PrimeScaled(screen, 1920);
                    using (Bitmap direct = scaled(search, 960))
                    using (Bitmap reused = batch.CaptureScaled(search, 960))
                    using (var a = OpenCvSharp.Extensions.BitmapConverter.ToMat(direct))
                    using (var b = OpenCvSharp.Extensions.BitmapConverter.ToMat(reused))
                    {
                        bool foundA = GI_Subtitles.Services.OCR.DarkScreenSubtitleDetector.TryFindSubtitleRegion(a, out var rectA, out bool darkA, out _, out _);
                        bool foundB = GI_Subtitles.Services.OCR.DarkScreenSubtitleDetector.TryFindSubtitleRegion(b, out var rectB, out bool darkB, out _, out _);
                        Assert.IsTrue(foundA, "The replay must contain a detectable dark-screen subtitle.");
                        Assert.AreEqual(foundA, foundB);
                        Assert.AreEqual(darkA, darkB);
                        Assert.IsTrue(Math.Abs(rectA.Top - rectB.Top) <= 3);
                        Assert.AreEqual(1, batch.PhysicalCaptures);
                    }
                }
            }
        }
    }
}
