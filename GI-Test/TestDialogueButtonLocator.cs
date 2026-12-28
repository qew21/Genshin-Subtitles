using GI_Subtitles.Services.OCR;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;

namespace GI_Test
{
    [TestClass]
    public class TestDialogueButtonLocator
    {
        [TestMethod]
        [DataRow(1280, 720, 1)]
        [DataRow(1920, 1080, 3)]
        [DataRow(1920, 810, 4)]
        public void ClickAnywhereInChoiceKeepsBothLinesAndExcludesNeighbours(int width, int height, int channels)
        {
            var type = channels == 1 ? MatType.CV_8UC1 :
                channels == 3 ? MatType.CV_8UC3 : MatType.CV_8UC4;
            using (var frame = new Mat(height, width, type, Scalar.All(128)))
            {
                int x = width * 2 / 3;
                int y = height / 2;
                int r = height / 36;
                DrawChoice(frame, x, y - 5 * r / 2, r, false);
                DrawChoice(frame, x, y, r, false);
                DrawChoice(frame, x, y + 5 * r / 2, r, false);

                foreach (int px in new[] { x, x + r * 2, x + 12 * r })
                {
                    var pointer = new Point(px, y + r / 2);
                    Assert.IsTrue(DialogueButtonLocator.TryLocate(frame, pointer, out var button, out var text));
                    Assert.IsTrue(button.Contains(pointer));
                    Assert.IsTrue(text.Left > x + r / 2 && text.Left < x + r);
                    Assert.IsTrue(text.Right >= x + 12 * r);
                    Assert.IsTrue(text.Top <= y - 2 * r / 3 && text.Bottom >= y + 2 * r / 3);
                    Assert.IsTrue(button.Top > y - r * 3 / 2 && button.Bottom < y + r * 3 / 2);
                }
                Assert.IsFalse(DialogueButtonLocator.TryLocate(frame, new Point(x, y + r * 5 / 4), out _, out _));
            }
        }

        [TestMethod]
        public void HighlightedNonEllipsisChoiceWorksWithDesktopPadding()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC4, Scalar.Black))
            {
                DrawChoice(frame, 1210, 600, 30, true);
                Assert.IsTrue(DialogueButtonLocator.TryLocate(frame, new Point(1530, 600), out var button, out var text));
                Assert.IsTrue(button.Contains(new Point(1210, 600)));
                Assert.IsTrue(text.Left > 1225 && text.Left < 1240);
                Assert.IsFalse(DialogueButtonLocator.TryLocate(frame, new Point(1690, 600), out _, out _));
            }
        }

        [TestMethod]
        public void DimGoldQuestMarkerDoesNotLoseTheFirstWord()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(128)))
            {
                Cv2.Rectangle(frame, new Rect(1205, 690, 540, 60), Scalar.All(40), -1);
                Cv2.Circle(frame, new Point(1235, 720), 14, new Scalar(0, 106, 113), -1);
                var gold = new Scalar(50, 200, 250);
                Cv2.PutText(frame, "!", new Point(1232, 727), HersheyFonts.HersheySimplex, 0.6, gold, 2);
                Cv2.PutText(frame, "A special quest", new Point(1265, 730), HersheyFonts.HersheySimplex, 0.85, gold, 2);
                Assert.IsTrue(DialogueButtonLocator.TryLocate(frame, new Point(1500, 720), out var button, out var text));
                Assert.IsTrue(button.Contains(new Point(1235, 720)));
                Assert.IsTrue(text.Left > 1249 && text.Left < 1265);
            }
        }

        [TestMethod]
        public void WeakPanelNeedsBothAnEllipsisBubbleAndAdjacentText()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(55)))
            {
                var pointer = new Point(1590, 720);
                var center = new Point(1220, 720);
                Cv2.Ellipse(frame, center, new Size(18, 15), 0, 0, 360, Scalar.White, -1);
                foreach (int x in new[] { 1211, 1220, 1229 })
                    Cv2.Circle(frame, new Point(x, 720), 2, Scalar.All(90), -1, LineTypes.AntiAlias);
                Assert.IsFalse(DialogueButtonLocator.TryLocate(frame, pointer, out _, out _));
                Cv2.PutText(frame, "Continue", new Point(1250, 729), HersheyFonts.HersheySimplex, 0.9, Scalar.White, 2);
                Assert.IsTrue(DialogueButtonLocator.TryLocate(frame, pointer, out var button, out var text));
                Assert.IsTrue(button.Contains(center));
                Assert.IsTrue(text.Left > 1238 && text.Left < 1250);
                Assert.IsFalse(DialogueButtonLocator.TryLocate(frame, new Point(1500, 770), out _, out _));
                Cv2.Ellipse(frame, center, new Size(18, 15), 0, 0, 360, Scalar.White, -1);
                Assert.IsFalse(DialogueButtonLocator.TryLocate(frame, pointer, out _, out _));
                Cv2.Rectangle(frame, new Rect(1200, 700, 40, 40), Scalar.All(55), -1);
                Assert.IsFalse(DialogueButtonLocator.TryLocate(frame, pointer, out _, out _));
            }
        }

        [TestMethod]
        public void UnframedTextIconsAndOrdinarySubtitlesAreNotChoices()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(45)))
            {
                Cv2.PutText(frame, "A line of ordinary subtitles", new Point(800, 920),
                    HersheyFonts.HersheySimplex, 1.4, Scalar.White, 3);
                Cv2.Circle(frame, new Point(1300, 620), 16, Scalar.White, -1);
                Cv2.PutText(frame, "Quest tracker", new Point(1332, 630),
                    HersheyFonts.HersheySimplex, 0.8, Scalar.White, 2);
                foreach (var pointer in new[] { new Point(1350, 620), new Point(1200, 910),
                    new Point(-1, 200), new Point(1920, 620) })
                    Assert.IsFalse(DialogueButtonLocator.TryLocate(frame, pointer, out _, out _));
            }
        }

        internal static void DrawChoice(Mat frame, int x, int y, int r, bool highlight)
        {
            Scalar bar = Scalar.All(highlight ? 230 : 50);
            Scalar ink = Scalar.All(highlight ? 60 : 240);
            Cv2.Circle(frame, new Point(x, y), r, bar, -1);
            Cv2.Rectangle(frame, Rect.FromLTRB(x, y - r, x + r * 14, y + r), bar, -1);
            Cv2.Circle(frame, new Point(x, y), r / 2, ink, -1);
            if (highlight)
                Cv2.PutText(frame, "!", new Point(x - 3, y + 7), HersheyFonts.HersheySimplex, 0.6, bar, 2);
            else
                for (int i = -1; i <= 1; i++)
                    Cv2.Circle(frame, new Point(x + i * r / 4, y), 2, bar, -1);
            Cv2.PutText(frame, "A long choice", new Point(x + r, y - r / 10),
                HersheyFonts.HersheySimplex, r / 40.0, ink, 2);
            Cv2.PutText(frame, "continues", new Point(x + r, y + r * 2 / 3),
                HersheyFonts.HersheySimplex, r / 40.0, ink, 2);
        }
    }
}
