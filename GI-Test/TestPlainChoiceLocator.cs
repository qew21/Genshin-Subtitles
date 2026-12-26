using GI_Subtitles.Services.OCR;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;

namespace GI_Test
{
    [TestClass]
    public class TestPlainChoiceLocator
    {
        [TestMethod]
        [DataRow(1280, 720, 1, 4)]
        [DataRow(1920, 1080, 3, 35)]
        [DataRow(1920, 810, 4, 65)]
        public void DetectsTheWholeColumnBeforeSelectingARow(int width, int height, int channels, int percent)
        {
            var type = channels == 1 ? MatType.CV_8UC1 :
                channels == 3 ? MatType.CV_8UC3 : MatType.CV_8UC4;
            using (var frame = new Mat(height, width, type, Scalar.All(130)))
            {
                int h = height / 16;
                var first = new Rect(width * percent / 100, height / 4, h * 8, h);
                var second = new Rect(first.X, first.Bottom + h / 3, first.Width, h);
                Draw(frame, first, "Take the road", false);
                Draw(frame, second, "Stay here", true);
                using (var gray = new Mat())
                {
                    if (channels == 1) frame.CopyTo(gray);
                    else Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
                    var panels = PlainChoiceLocator.Detect(gray);
                    Assert.AreEqual(2, panels.Count);
                    Assert.IsTrue(PlainChoiceLocator.IsNeighbour(panels[0].Button, panels[1].Button));
                    for (int i = 0; i < panels.Count; i++)
                    {
                        var row = i == 0 ? first : second;
                        foreach (var x in new[] { row.X + h, row.X + row.Width / 2, row.Right - h })
                        {
                            var p = new Point(x, row.Y + h / 2);
                            Assert.IsTrue(PlainChoiceLocator.TryLocate(frame, p, false, out Rect button, out Rect text));
                            Assert.AreEqual(panels[i].Button, button);
                            Assert.AreEqual(panels[i].Text, text);
                            Assert.IsTrue(button.Contains(p));
                            Assert.IsTrue(text.Left < row.Left + h && text.Right > row.Right - h);
                            Assert.IsTrue(text.Top > row.Top && text.Bottom < row.Bottom);
                            Assert.IsTrue(text.Contains(new Point(row.Left + h, row.Top + h / 2)));
                        }
                    }
                }
                foreach (var p in new[] { new Point(first.X + h, first.Bottom + h / 6),
                    new Point(first.X - h / 2, first.Y + h / 2), new Point(width, first.Y) })
                    Assert.IsFalse(PlainChoiceLocator.TryLocate(frame, p, true, out _, out _));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ASingleTextButtonSupportsHoverAndAnEmptyNeighbourIsIgnored(bool bright)
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(120)))
            {
                var row = new Rect(100, 680, 560, 64);
                var p = new Point(330, 710);
                Draw(frame, row, "Keep going", bright);
                Assert.IsTrue(PlainChoiceLocator.TryLocate(frame, p, false, out var button, out var text));
                Assert.IsTrue(PlainChoiceLocator.TryLocate(frame, p, true, out _, out var clickedText));
                Assert.AreEqual(text, clickedText);
                Assert.IsTrue(button.Contains(p));
                Draw(frame, new Rect(100, 760, 560, 64), "", false);
                Assert.IsTrue(PlainChoiceLocator.TryLocate(frame, p, false, out _, out _));
                Assert.IsFalse(PlainChoiceLocator.TryLocate(frame, new Point(345, 775), true, out _, out _));
            }
        }

        [TestMethod]
        public void ShortLabelNeedsConfirmationOrAnAlignedNeighbour()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(120)))
            {
                var point = new Point(330, 710);
                Draw(frame, new Rect(100, 680, 560, 64), "OK", true);
                Assert.IsFalse(PlainChoiceLocator.TryLocate(frame, point, false, out _, out _));
                Assert.IsTrue(PlainChoiceLocator.TryLocate(frame, point, true, out _, out _));
                Draw(frame, new Rect(100, 760, 560, 64), "Stay here", false);
                Assert.IsTrue(PlainChoiceLocator.TryLocate(frame, point, false, out _, out _));
            }
        }

        [TestMethod]
        public void OuterInkSurvivesTheTextValidationInset()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(120)))
            {
                var row = new Rect(100, 680, 560, 64);
                Draw(frame, row, "Keep going", false);
                // Separate punctuation near both ends and a tall stroke crossing
                // the inner validation band's top and bottom.
                Cv2.Circle(frame, new Point(row.Left + 5, 710), 1, Scalar.White, -1);
                Cv2.Circle(frame, new Point(row.Right - 5, 710), 1, Scalar.White, -1);
                Cv2.Line(frame, new Point(405, row.Top + 5), new Point(405, row.Bottom - 5), Scalar.White, 1);
                Assert.IsTrue(PlainChoiceLocator.TryLocate(frame, new Point(170, 710), false, out _, out Rect text));
                Assert.IsTrue(text.Left < row.Left + 4 && text.Right > row.Right - 4);
                Assert.IsTrue(text.Top < row.Top + 5 && text.Bottom > row.Bottom - 5);
            }
        }

        [TestMethod]
        public void UnframedSubtitlesDialoguePanelsHudBarsAndIconsDoNotTrainTheLocator()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(130)))
            {
                Cv2.PutText(frame, "This is an ordinary subtitle", new Point(300, 520),
                    HersheyFonts.HersheySimplex, 1.25, Scalar.White, 2);
                Draw(frame, new Rect(250, 745, 1400, 250), "The speaker continues", false);
                Draw(frame, new Rect(1000, 280, 512, 64), "", false);
                Cv2.Circle(frame, new Point(1060, 312), 16, Scalar.White, -1);
                Cv2.Rectangle(frame, new Rect(1100, 300, 278, 24), Scalar.White, -1);
                var layout = DialogueButtonLocator.Detect(frame);
                foreach (var p in new[] { new Point(435, 510), new Point(640, 865),
                    new Point(1060, 312), new Point(1210, 312) })
                {
                    Assert.IsFalse(PlainChoiceLocator.TryLocate(frame, p, true, out _, out _));
                    Assert.IsNull(layout.HitTest(p), $"A non-choice triggered at {p}");
                }
            }
        }

        internal static void Draw(Mat frame, Rect row, string label, bool bright)
        {
            Scalar fill = Scalar.All(bright ? 225 : 40);
            if (bright)
            {
                int r = row.Height / 2;
                Cv2.Circle(frame, new Point(row.X + r, row.Y + r), r, fill, -1);
                Cv2.Circle(frame, new Point(row.Right - r, row.Y + r), r, fill, -1);
                Cv2.Rectangle(frame, new Rect(row.X + r, row.Y, row.Width - 2 * r, row.Height), fill, -1);
            }
            else Cv2.Rectangle(frame, row, fill, -1);
            if (label.Length > 0)
                Cv2.PutText(frame, label, new Point(row.X + row.Height, row.Y + row.Height * 2 / 3),
                    HersheyFonts.HersheySimplex, row.Height / 54.0, Scalar.All(bright ? 30 : 235), 2);
        }
    }
}
