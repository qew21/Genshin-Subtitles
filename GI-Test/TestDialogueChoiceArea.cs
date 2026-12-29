using System;
using GI_Subtitles.Core.Overlay;
using GI_Subtitles.Services.OCR;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;
using Rectangle = System.Drawing.Rectangle;
using ScreenPoint = System.Drawing.Point;

namespace GI_Test
{
    [TestClass]
    public class TestDialogueChoiceArea
    {
        private static readonly RegionPair[] NoPairs = Array.Empty<RegionPair>();
        private static readonly Point Outside = new Point(-1, -1);

        [TestMethod]
        public void OnlyTheRightMiddleOfTheClientIsInteractiveEvenInsideCapturePadding()
        {
            var client = new Rectangle(-2300, -440, 1920, 1080);
            var area = new DialogueChoiceArea(client);
            var active = new Rectangle(client.Left + 864, client.Top + 162, 1056, 756);
            Assert.AreEqual(active, area.Active);
            Assert.IsTrue(client.Contains(area.Capture) && area.Capture.Contains(active));
            Assert.IsTrue(area.Capture.Left < active.Left && area.Capture.Top < active.Top &&
                area.Capture.Bottom > active.Bottom && area.Capture.Width < client.Width);
            Assert.AreNotEqual(Outside, area.Pointer(active.Location, NoPairs));
            Assert.AreNotEqual(Outside, area.Pointer(new ScreenPoint(active.Right - 1, active.Bottom - 1), NoPairs));
            foreach (var p in new[] { new ScreenPoint(active.Left - 1, active.Top),
                new ScreenPoint(active.Right, active.Top), new ScreenPoint(active.Left, active.Top - 1),
                new ScreenPoint(active.Left, active.Bottom), new ScreenPoint(0, 0) })
                Assert.AreEqual(Outside, area.Pointer(p, NoPairs), $"Unexpected choice location {p}");
        }

        [TestMethod]
        [DataRow(1366, 768)]
        [DataRow(2560, 1440)]
        [DataRow(3440, 1440)]
        [DataRow(3840, 2160)]
        public void CroppedPointerAndLearnedClientCoordinatesAgreeAcrossMonitors(int width, int height)
        {
            var client = new Rectangle(-width - 90, -250, width, height);
            var area = new DialogueChoiceArea(client);
            double scale = Math.Min(1, 1920.0 / width);
            Assert.AreEqual(Math.Min(1920, width), area.ClientSize.Width);
            Assert.AreEqual((int)Math.Round(height * scale), area.ClientSize.Height);
            Assert.IsTrue(area.FrameSize.Width < area.ClientSize.Width);
            Assert.IsTrue(area.FrameSize.Height < area.ClientSize.Height);
            foreach (var screen in new[] { new ScreenPoint(client.Left + width * 3 / 4, client.Top + height / 2),
                new ScreenPoint(area.Active.Right - 1, area.Active.Bottom - 1) })
            {
                var local = area.Pointer(screen, NoPairs);
                Assert.IsTrue(new Rect(0, 0, area.FrameSize.Width, area.FrameSize.Height).Contains(local));
                var restored = area.ToClient(new Rect(local.X, local.Y, 1, 1));
                Assert.AreEqual((int)((screen.X - client.Left) * scale), restored.X, 1.0);
                Assert.AreEqual((int)((screen.Y - client.Top) * scale), restored.Y, 1.0);
            }
        }

        [TestMethod]
        public void SecondarySubtitleCaptureExcludesOnlyItsPixelsAndNotTheDisplayOrAnotherMonitor()
        {
            var client = new Rectangle(-1920, -200, 1920, 1080);
            var area = new DialogueChoiceArea(client);
            var screen = new ScreenPoint(-512, 625);
            var subtitle = new OverlayRect(-600, 600, 500, 100);
            var pairs = new[]
            {
                new RegionPair(1, new OverlayRect(1320, 600, 500, 100), subtitle),
                new RegionPair(2, OverlayRect.Invalid, OverlayRect.Invalid)
            };
            var mapped = area.Pointer(screen, NoPairs);
            Assert.AreNotEqual(Outside, mapped);
            Assert.AreEqual(mapped, area.Pointer(screen, pairs));
            pairs[1] = new RegionPair(2, subtitle, OverlayRect.Invalid);
            Assert.AreEqual(Outside, area.Pointer(screen, pairs));
            Assert.AreNotEqual(Outside, area.Pointer(new ScreenPoint(screen.X, subtitle.Y - 1), pairs));
            pairs[1] = new RegionPair(2, new OverlayRect(client.X, client.Y, client.Width, client.Height),
                OverlayRect.Invalid);
            Assert.AreEqual(mapped, area.Pointer(screen, pairs));
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void BothLinesOfAChoiceAtThePointerBoundaryRemainInTheOcrCrop(bool top)
        {
            var area = new DialogueChoiceArea(new Rectangle(0, 0, 1920, 1080));
            int y = top ? area.Active.Top + 2 : area.Active.Bottom - 3;
            var p = area.Pointer(new ScreenPoint(1400, y), NoPairs);
            using (var frame = new Mat(area.FrameSize, MatType.CV_8UC3, Scalar.All(128)))
            {
                TestDialogueButtonLocator.DrawChoice(frame, p.X - 120, p.Y, 30, false);
                var row = area.Detect(frame).HitTest(p);
                Assert.IsNotNull(row);
                var text = area.ToClient(row.Text);
                Assert.IsTrue(text.Top <= y - 20 && text.Bottom >= y + 20);
                Assert.IsTrue(text.Left <= 1310 && text.Right > 1400);
                var outside = new ScreenPoint(1400, top ? area.Active.Top - 1 : area.Active.Bottom);
                Assert.AreEqual(Outside, area.Pointer(outside, NoPairs));
            }
        }

        [TestMethod]
        public void MinimumWindowSizeDoesNotApplyToTheNarrowerCrop()
        {
            var area = new DialogueChoiceArea(new Rectangle(0, 0, 512, 320));
            Assert.IsTrue(area.FrameSize.Width < 320);
            var p = area.Pointer(new ScreenPoint(398, 150), NoPairs);
            using (var frame = new Mat(area.FrameSize, MatType.CV_8UC3, Scalar.All(128)))
            {
                TestDialogueButtonLocator.DrawChoice(frame, p.X - 48, p.Y, 10, false);
                Assert.IsNotNull(area.Detect(frame).HitTest(p));
            }
        }

        [TestMethod]
        public void MovingEmptyPanelsSkipContourSearchAndAChangedPixelInvalidatesTheCache()
        {
            var area = new DialogueChoiceArea(new Rectangle(-1920, 20, 1920, 1080));
            using (var image = new Mat(area.FrameSize, MatType.CV_8UC1, Scalar.All(130)))
            {
                for (int i = 0; i < 5; i++)
                {
                    image.SetTo(Scalar.All(130 + i));
                    Cv2.Rectangle(image, new Rect(100 + i, 310, 600, 60), Scalar.All(40), -1);
                    Assert.AreSame(DialogueButtonLocator.Layout.NoInk, area.Detect(image));
                    Assert.IsFalse(area.LayoutReused);
                }
                Assert.IsFalse(area.Detect(image).HasRows);
                Assert.IsTrue(area.LayoutReused);
                image.Set<byte>(image.Rows - 1, image.Cols - 1, 135);
                Assert.AreSame(DialogueButtonLocator.Layout.NoInk, area.Detect(image));
                Assert.IsFalse(area.LayoutReused);
                TestDialogueButtonLocator.DrawChoice(image, 160, 340, 30, true);
                var layout = area.Detect(image);
                Assert.IsNotNull(layout.HitTest(new Point(320, 340)));
                Assert.IsFalse(area.LayoutReused);
                Assert.AreSame(layout, area.Detect(image));
                Assert.IsTrue(area.LayoutReused);
                var nextWindow = new DialogueChoiceArea(area.Client);
                Assert.AreNotSame(layout, nextWindow.Detect(image));
                Assert.IsFalse(nextWindow.LayoutReused);
            }
        }

        [TestMethod]
        [DataRow("I", false)]
        [DataRow("!", true)]
        [DataRow("OK", false)]
        [DataRow("No", true)]
        public void ShortSingleChoiceSurvivesTheInkCheck(string text, bool inverted)
        {
            var area = new DialogueChoiceArea(new Rectangle(0, 0, 3840, 2160));
            using (var image = new Mat(area.FrameSize, MatType.CV_8UC4, Scalar.All(128)))
            {
                var paper = Scalar.All(inverted ? 230 : 40);
                var ink = Scalar.All(inverted ? 45 : 220);
                Cv2.Rectangle(image, new Rect(110, 320, 340, 68), paper, -1);
                Cv2.Circle(image, new Point(144, 354), 17, ink, -1);
                Cv2.PutText(image, text, new Point(178, 363), HersheyFonts.HersheySimplex,
                    0.95, ink, 2, LineTypes.AntiAlias);
                Assert.IsNotNull(area.Detect(image).HitTest(new Point(205, 354)));
            }
        }

        [TestMethod]
        public void WidelySpacedPlainGlyphsSurviveTheInkCheck()
        {
            var area = new DialogueChoiceArea(new Rectangle(0, 0, 1920, 1080));
            using (var image = new Mat(area.FrameSize, MatType.CV_8UC1, Scalar.All(130)))
            {
                Cv2.Rectangle(image, new Rect(100, 310, 680, 64), Scalar.All(40), -1);
                foreach (int x in new[] { 275, 435, 595 })
                    Cv2.Rectangle(image, new Rect(x, 328, 5, 28), Scalar.All(220), -1);
                Assert.IsNotNull(area.Detect(image).HitTest(new Point(435, 340)));
            }
        }

        [TestMethod]
        public void ReusedFrameKeepsFreshClickTimesAndReusedBlankStillConfirms()
        {
            var area = new DialogueChoiceArea(new Rectangle(0, 0, 1920, 1080));
            var point = new Point(400, 300);
            using (var tracker = new DialogueChoiceTracker())
            {
                for (int i = 0; i < 3; i++)
                {
                    var image = new Mat(area.FrameSize, MatType.CV_8UC3, Scalar.All(128));
                    TestDialogueButtonLocator.DrawChoice(image, 300, 300, 30, false);
                    tracker.Observe(image, 100 + i * 320, Outside, area.Detect(image));
                    Assert.AreEqual(i > 0, area.LayoutReused);
                }
                // The first frame is already expired. A fast press must hit the latest one.
                Assert.IsTrue(tracker.Press(point, 760));
                tracker.Release(point, 775);
                Assert.IsNotNull(tracker.Current(Outside, 780));
                for (int i = 0; i < 2; i++)
                {
                    var blank = new Mat(area.FrameSize, MatType.CV_8UC3, Scalar.All(128));
                    tracker.Observe(blank, 810 + i * 90, Outside, area.Detect(blank));
                    Assert.AreEqual(i > 0, area.LayoutReused);
                    Assert.AreEqual(i > 0, tracker.Confirmed);
                }
            }
        }

        [TestMethod]
        public void OnlySettledPointersRequestCapturesAndEmptyRegionsBackOff()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                var inside = new Point(100, 100);
                for (int time = 0; time < 1000; time += 40)
                {
                    Assert.IsFalse(tracker.ShouldCapture(Outside, time, true));
                    Assert.IsFalse(tracker.ShouldCapture(new Point(100 + time, 100), time));
                }
                Assert.IsFalse(tracker.Press(inside, 1000));
                Assert.IsFalse(tracker.TrackingClick);
                Assert.IsFalse(tracker.ShouldCapture(inside, 1000));
                Assert.IsFalse(tracker.ShouldCapture(inside, 1040));
                Assert.IsTrue(tracker.ShouldCapture(inside, 1080));
                Assert.IsFalse(tracker.ShouldCapture(inside, 1280));
                Assert.IsTrue(tracker.ShouldCapture(inside, 1320));
                Assert.IsFalse(tracker.ShouldCapture(inside, 1760));
                Assert.IsTrue(tracker.ShouldCapture(inside, 1800));
                Assert.IsFalse(tracker.ShouldCapture(inside, 2440));
                Assert.IsTrue(tracker.ShouldCapture(inside, 2600));
                Assert.IsFalse(tracker.ShouldCapture(Outside, 3600));
                Assert.IsFalse(tracker.ShouldCapture(inside, 3640, true));
                Assert.IsTrue(tracker.ShouldCapture(inside, 3680, true));
            }
        }

        [TestMethod]
        public void SubtitlePressDoesNotRequestCaptureAndMovingAwayAfterReleaseStillConfirmsAValidChoice()
        {
            var area = new DialogueChoiceArea(new Rectangle(0, 0, 1920, 1080));
            var screen = new ScreenPoint(1400, 840);
            var choice = area.Pointer(screen, NoPairs);
            var excluded = area.Pointer(screen, new[]
            {
                new RegionPair(1, new OverlayRect(400, 825, 1200, 130), OverlayRect.Invalid)
            });
            Assert.AreEqual(Outside, excluded);
            using (var tracker = new DialogueChoiceTracker())
            {
                var frame = new Mat(area.FrameSize, MatType.CV_8UC3, Scalar.All(128));
                TestDialogueButtonLocator.DrawChoice(frame, choice.X - 120, choice.Y, 30, false);
                tracker.Observe(frame, 100, excluded, area.Detect(frame));
                Assert.IsNull(tracker.Current(excluded, 270));
                Assert.IsFalse(tracker.Press(excluded, 280));
                tracker.Release(excluded, 295);
                Assert.IsFalse(tracker.TrackingClick);
                Assert.IsNull(tracker.Current(excluded, 300));

                Assert.IsTrue(tracker.Press(choice, 310));
                tracker.Release(excluded, 325);
                Assert.IsFalse(tracker.TrackingClick);
                Assert.IsTrue(tracker.Press(choice, 340));
                tracker.Release(choice, 355);
                Assert.IsNotNull(tracker.Current(excluded, 360));
                for (int i = 0; i < 2; i++)
                {
                    var blank = new Mat(area.FrameSize, MatType.CV_8UC3, Scalar.All(128));
                    tracker.Observe(blank, 410 + i * 90, excluded, area.Detect(blank));
                    Assert.AreEqual(i == 1, tracker.Confirmed);
                }
            }
        }
    }
}
