using GI_Subtitles.Services.OCR;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;

namespace GI_Test
{
    [TestClass]
    public class DarkScreenSubtitleDetectorTests
    {
        [TestMethod]
        public void CenteredWhiteTextOnBlack_IsDetected()
        {
            using (var image = new Mat(540, 1200, MatType.CV_8UC3, Scalar.Black))
            {
                Cv2.PutText(
                    image,
                    "Previously, the witch told the little girl about the flower",
                    new Point(90, 245),
                    HersheyFonts.HersheySimplex,
                    0.95,
                    Scalar.White,
                    2,
                    LineTypes.AntiAlias);
                Cv2.PutText(
                    image,
                    "What happened after that, and was her friend rescued?",
                    new Point(130, 290),
                    HersheyFonts.HersheySimplex,
                    0.95,
                    Scalar.White,
                    2,
                    LineTypes.AntiAlias);

                bool found = DarkScreenSubtitleDetector.TryFindSubtitleRegion(
                    image,
                    out Rect region,
                    out bool isDark,
                    out double darkRatio,
                    out _);

                Assert.IsTrue(isDark);
                Assert.IsTrue(found);
                Assert.IsTrue(darkRatio > 0.90);
                Assert.IsTrue(region.Width > image.Width * 0.50);
                Assert.IsTrue(region.Top < 230 && region.Bottom > 270);
            }
        }

        [TestMethod]
        public void PureBlackFrame_IsDarkButHasNoSubtitleCandidate()
        {
            using (var image = new Mat(540, 1200, MatType.CV_8UC3, Scalar.Black))
            {
                bool found = DarkScreenSubtitleDetector.TryFindSubtitleRegion(
                    image,
                    out _,
                    out bool isDark,
                    out _,
                    out _);

                Assert.IsTrue(isDark);
                Assert.IsFalse(found);
            }
        }

        [TestMethod]
        public void YellowContinuePrompt_IsNotTreatedAsSubtitle()
        {
            using (var image = new Mat(540, 1200, MatType.CV_8UC3, Scalar.Black))
            {
                Cv2.PutText(
                    image,
                    "Click to continue",
                    new Point(430, 290),
                    HersheyFonts.HersheySimplex,
                    1.0,
                    new Scalar(0, 210, 255),
                    2,
                    LineTypes.AntiAlias);

                bool found = DarkScreenSubtitleDetector.TryFindSubtitleRegion(
                    image,
                    out _,
                    out bool isDark,
                    out _,
                    out _);

                Assert.IsTrue(isDark);
                Assert.IsFalse(found);
            }
        }

        [TestMethod]
        public void MultiLineCenterText_IsPreferredOverBottomContinuePrompt()
        {
            using (var image = new Mat(540, 1200, MatType.CV_8UC3, Scalar.Black))
            {
                string[] lines =
                {
                    "There was another traveler who spoke in an ancient tongue",
                    "That person had been using us from the very beginning",
                    "It reminded you of the complicated feelings once buried",
                    "The young dragon was still small but would grow stronger",
                    "One day it would become a truly magnificent dragon"
                };

                for (int index = 0; index < lines.Length; index++)
                {
                    Cv2.PutText(
                        image,
                        lines[index],
                        new Point(80 + index * 8, 170 + index * 42),
                        HersheyFonts.HersheySimplex,
                        0.72,
                        Scalar.White,
                        2,
                        LineTypes.AntiAlias);
                }

                Cv2.PutText(
                    image,
                    "Click to continue",
                    new Point(480, 475),
                    HersheyFonts.HersheySimplex,
                    0.65,
                    Scalar.White,
                    2,
                    LineTypes.AntiAlias);

                bool found = DarkScreenSubtitleDetector.TryFindSubtitleRegion(
                    image,
                    out Rect region,
                    out bool isDark,
                    out _,
                    out _);

                Assert.IsTrue(isDark);
                Assert.IsTrue(found);
                Assert.IsTrue(region.Top < 180, $"Expected the first text row, got {region}");
                Assert.IsTrue(region.Bottom > 350, $"Expected the last text row, got {region}");
                Assert.IsTrue(region.Bottom < 440, $"Continue prompt should be excluded, got {region}");
            }
        }

        [TestMethod]
        public void BrightScene_DoesNotEnterDarkScreenMode()
        {
            using (var image = new Mat(540, 1200, MatType.CV_8UC3, Scalar.All(180)))
            {
                Cv2.PutText(
                    image,
                    "Normal subtitle",
                    new Point(350, 280),
                    HersheyFonts.HersheySimplex,
                    1.0,
                    Scalar.White,
                    2,
                    LineTypes.AntiAlias);

                bool found = DarkScreenSubtitleDetector.TryFindSubtitleRegion(
                    image,
                    out _,
                    out bool isDark,
                    out _,
                    out _);

                Assert.IsFalse(isDark);
                Assert.IsFalse(found);
            }
        }

        [TestMethod]
        public void UltraHighResolutionFrame_ReturnsCoordinatesInOriginalSpace()
        {
            using (var image = new Mat(4320, 7680, MatType.CV_8UC1, Scalar.Black))
            {
                Cv2.PutText(
                    image,
                    "A high resolution subtitle should be analyzed at a bounded size",
                    new Point(1040, 2240),
                    HersheyFonts.HersheySimplex,
                    6.4,
                    Scalar.White,
                    16,
                    LineTypes.AntiAlias);

                bool found = DarkScreenSubtitleDetector.TryFindSubtitleRegion(
                    image,
                    out Rect region,
                    out bool isDark,
                    out _,
                    out _);

                Assert.IsTrue(isDark);
                Assert.IsTrue(found);
                Assert.IsTrue(region.Width > 3600, $"Expected original-space width, got {region}");
                Assert.IsTrue(region.Top > 1800 && region.Bottom < 2600, $"Unexpected mapped region: {region}");
            }
        }
    }

    [TestClass]
    public class DialogueOptionDetectorTests
    {
        [TestMethod]
        [DataRow(640, 360, 4, 1, 3)]
        [DataRow(1280, 720, 12, 3, 4)]
        [DataRow(1920, 1080, 6, 1, 1)]
        [DataRow(1920, 1080, 16, 4, 3)]
        [DataRow(2560, 1080, 11, 3, 4)]
        public void ChoicesUseObservedIconSizeAndKeepBothRows(int width, int height,
            int pitch, int radius, int channels)
        {
            var type = channels == 1 ? MatType.CV_8UC1 :
                channels == 3 ? MatType.CV_8UC3 : MatType.CV_8UC4;
            using (var frame = new Mat(height, width, type, Scalar.All(57)))
            {
                int x = width * 64 / 100;
                int[] rows = { height / 2, height * 2 / 3 };
                foreach (int y in rows)
                {
                    Cv2.Ellipse(frame, new Point(x, y), new Size(2 * pitch, 2 * pitch),
                        0, 0, 360, Scalar.All(230), -1);
                    for (int i = -1; i <= 1; i++)
                        Cv2.Circle(frame, new Point(x + i * pitch, y), radius,
                            Scalar.All(75), -1, LineTypes.AntiAlias);
                    Cv2.PutText(frame, "Choice", new Point(x + 3 * pitch, y + pitch),
                        HersheyFonts.HersheySimplex, pitch / 12.0, Scalar.White, 1);
                }
                Assert.IsTrue(DialogueOptionDetector.TryFindTextRegion(frame,
                    out var crop, out _, out var markers, 0.74));
                Assert.AreEqual(2, markers.Count);
                for (int i = 0; i < rows.Length; i++)
                    Assert.AreEqual(rows[i], markers[i], 2.0);
                Assert.IsTrue(crop.Left > x + pitch && crop.Left <= x + 3 * pitch);
                Assert.IsTrue(crop.Top < rows[0] && crop.Bottom > rows[1] + pitch);
                Assert.IsTrue(crop.Right <= width && crop.Bottom <= height);
            }
        }

        [TestMethod]
        public void OrdinaryTextAndUnevenDotsDoNotTriggerChoiceOcr()
        {
            using (var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.All(50)))
            {
                Cv2.PutText(frame, "Waiting ... 123", new Point(680, 400),
                    HersheyFonts.HersheySimplex, 1, Scalar.White, 2);
                Cv2.Rectangle(frame, new Rect(700, 500, 64, 28), Scalar.White, -1);
                foreach (int x in new[] { 710, 717, 732 })
                    Cv2.Circle(frame, new Point(x, 514), 2, Scalar.All(100), -1);
                Assert.IsFalse(DialogueOptionDetector.TryFindTextRegion(frame, out _, out _));
            }
        }

        [TestMethod]
        public void StaticChoice_IgnoresAnimatedSceneAndOverlayAboveMarker()
        {
            using (var screen = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(50)))
            {
                Cv2.Rectangle(screen, new Rect(1300, 650, 28, 10), Scalar.White, -1);
                foreach (int x in new[] { 5, 14, 23 })
                    Cv2.Circle(screen, new Point(1300 + x, 655), 2, Scalar.All(105), -1, LineTypes.AntiAlias);
                Cv2.PutText(screen, "Choice one", new Point(1350, 662), HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
                Assert.IsTrue(DialogueOptionDetector.TryFindTextRegion(screen, out var crop, out _, out var markers, 0.74));
                var desktop = new System.Drawing.Rectangle(0, 0, 3840, 2160);
                using (var frame = new Mat(screen, crop))
                {
                    var snapshot = new DialogueOptionSnapshot(frame, desktop, crop, markers, 1);
                    var initial = ImageProcessor.ComputeRobustHash(frame);
                    int oldChanges = 0;
                    for (int i = 0; i < 35; i++)
                    {
                        Cv2.Rectangle(frame, new Rect(0, 0, frame.Width, 300), Scalar.All(55), -1);
                        Cv2.Rectangle(frame, new Rect(20 + 9 * i, 12, 70, 28), Scalar.White, -1);
                        string hash = ImageProcessor.ComputeRobustHash(frame);
                        if (hash != initial) oldChanges++;
                        initial = hash;
                        Assert.IsNull(snapshot.ChangeReason(frame, desktop, crop, markers));
                    }
                    Assert.IsTrue(oldChanges > 0);
                    Cv2.PutText(frame, "!", new Point(155, 662 - crop.Y), HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
                    Assert.IsNotNull(snapshot.ChangeReason(frame, desktop, crop, markers));
                }
            }
        }

        [TestMethod]
        public void ChoiceRows_DetectNewMarkersUnmarkedTextAndScreenChanges()
        {
            var desktop = new System.Drawing.Rectangle(-1920, 0, 1920, 1080);
            var crop = new Rect(1300, 90, 535, 630);
            var rows = new System.Collections.Generic.List<int> { 680 };
            using (var frame = new Mat(crop.Size, MatType.CV_8UC1, Scalar.All(70)))
            {
                var snapshot = new DialogueOptionSnapshot(frame, desktop, crop, rows, 1);
                snapshot.AddTextLine(frame, 330, 355);
                Assert.IsNull(snapshot.ChangeReason(frame, desktop, crop, rows));
                Assert.AreEqual("marker-count", snapshot.ChangeReason(frame, desktop, crop, new System.Collections.Generic.List<int> { 500, 680 }));
                Assert.AreEqual("marker-position", snapshot.ChangeReason(frame, desktop, crop, new System.Collections.Generic.List<int> { 635 }));
                Assert.IsNotNull(snapshot.ChangeReason(frame, new System.Drawing.Rectangle(0, 0, 1920, 1080), crop, rows));
                Cv2.Rectangle(frame, new Rect(15, 334, 2, 2), Scalar.White, -1);
                Assert.IsNull(snapshot.ChangeReason(frame, desktop, crop, rows));
                Cv2.Rectangle(frame, new Rect(15, 334, 8, 10), Scalar.White, -1);
                Assert.IsNotNull(snapshot.ChangeReason(frame, desktop, crop, rows));
            }
        }

        [TestMethod]
        public void UltraHighResolutionFrame_ReturnsCoordinatesInOriginalSpace()
        {
            using (var image = new Mat(4320, 7680, MatType.CV_8UC1, Scalar.White))
            {
                // Verify that downsampling preserves the icon and the original crop coordinates.
                const int markerX = 5600;
                const int markerY = 2440;
                Cv2.Rectangle(image, new Rect(markerX, markerY, 112, 40), Scalar.White, -1);
                foreach (int x in new[] { 20, 56, 92 })
                {
                    Cv2.Circle(
                        image,
                        new Point(markerX + x, markerY + 20),
                        8,
                        Scalar.All(105),
                        -1,
                        LineTypes.AntiAlias);
                }

                bool found = DialogueOptionDetector.TryFindTextRegion(
                    image,
                    out Rect region,
                    out double confidence,
                    0.70);

                Assert.IsTrue(found, $"Expected marker match, confidence={confidence:F3}");
                Assert.IsTrue(region.Left > markerX, $"Expected original-space coordinates, got {region}");
                Assert.IsTrue(region.Right > 7200, $"Expected a scaled text region, got {region}");
            }
        }
    }
}
