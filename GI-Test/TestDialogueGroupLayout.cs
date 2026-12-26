using GI_Subtitles.Services.OCR;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;

namespace GI_Test
{
    [TestClass]
    public class TestDialogueGroupLayout
    {
        private static Rect CheckRow(Mat frame, int y, params int[] positions)
        {
            Rect first = default;
            for (int i = 0; i < positions.Length; i++)
            {
                var point = new Point(positions[i], y + (i % 3 - 1) * 4);
                Assert.IsTrue(DialogueButtonLocator.TryLocate(frame, point, out var button, out var text),
                    $"No choice at {point}");
                Assert.IsTrue(button.Contains(point));
                if (i == 0) first = text;
                else Assert.AreEqual(first, text, $"Moving within one row changed the OCR crop at {point}");
            }
            return first;
        }

        [TestMethod]
        public void DifferentIconWidthsAndHighlightShareTheSameTextColumn()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(128)))
            {
                const int x = 480;
                int[] radii = { 15, 10, 13 };
                for (int i = 0; i < radii.Length; i++)
                {
                    int y = 300 + 80 * i;
                    bool light = i == 1;
                    TestDialogueButtonLocator.DrawChoice(frame, x, y, 30, light);
                    Cv2.Rectangle(frame, new Rect(x - 16, y - 16, 33, 33), Scalar.All(light ? 230 : 50), -1);
                    Cv2.Ellipse(frame, new Point(x, y), new Size(radii[i], 15), 0, 0, 360,
                        Scalar.All(light ? 60 : 240), -1);
                }

                int left = -1;
                for (int i = 0; i < radii.Length; i++)
                {
                    int y = 300 + 80 * i;
                    Rect text = CheckRow(frame, y, x, x + 35, x + 120, x + 240, x + 390);
                    if (i == 0) left = text.Left;
                    Assert.AreEqual(left, text.Left);
                    Assert.IsTrue(text.Left > x + 15 && text.Left <= x + 30);
                    Assert.IsTrue(text.Top < y && text.Bottom > y && text.Top > y - 40 && text.Bottom < y + 40);
                }
            }
        }

        [TestMethod]
        public void SeparateNumberAndButtonSelectTheSameTextButTheirGapIsNotClickable()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(140)))
            {
                TestDialogueButtonLocator.DrawChoice(frame, 400, 490, 30, false);
                Cv2.Circle(frame, new Point(340, 490), 16, Scalar.Black, -1);
                Cv2.PutText(frame, "1", new Point(335, 496), HersheyFonts.HersheySimplex, 0.55, Scalar.White, 2);
                Rect text = CheckRow(frame, 490, 340, 400, 445, 540, 790);
                Assert.IsTrue(text.Left > 415 && text.Left <= 430);
                Assert.IsFalse(DialogueButtonLocator.TryLocate(frame, new Point(363, 490), out _, out _));
            }
        }

        [TestMethod]
        public void MovingBetweenBadgeAndBodyKeepsOnePreviewAndOneClickTarget()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(140));
                TestDialogueButtonLocator.DrawChoice(frame, 400, 490, 30, false);
                var badge = new Point(340, 490);
                var tail = new Point(780, 490);
                Cv2.Circle(frame, badge, 16, Scalar.Black, -1);
                tracker.Observe(frame, 100, badge, DialogueButtonLocator.Detect(frame));
                var preview = tracker.Current(badge, 280);
                Assert.IsNotNull(preview);
                Assert.AreSame(preview, tracker.Current(tail, 300));
                tracker.Press(tail, 320);
                tracker.Release(badge, 350);
                Assert.AreSame(preview, tracker.Current(badge, 370));
                Assert.IsTrue(tracker.TrackingClick);
                tracker.Observe(new Mat(frame.Size(), frame.Type(), Scalar.Black), 400, badge);
                tracker.Observe(new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black), 520, badge);
                Assert.IsTrue(tracker.Confirmed);
            }
        }

        [TestMethod]
        public void SmallSingleRowIsEnlargedOnlyForOcrAndTrackingKeepsItsOriginalCoordinates()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.All(130));
                TestDialogueButtonLocator.DrawChoice(frame, 200, 330, 18, false);
                var pointer = new Point(300, 330);
                tracker.Observe(frame, 100, pointer);
                var target = tracker.Current(pointer, 300);
                Assert.IsNotNull(target);
                Assert.IsFalse(target.Row.Paired);
                using (var image = target.CopyForOcr())
                {
                    Assert.IsTrue(image.Height > target.Text.Height);
                    Assert.AreEqual(target.Text.Height * image.Width, target.Text.Width * image.Height);
                }
                Assert.AreEqual(target.Text.Size, target.Image.Size());
                Assert.IsTrue(target.SameText(frame, 0.99));
            }
        }

        [TestMethod]
        [DataRow(-1, true)]
        [DataRow(1, false)]
        public void ARepeatedSymbolAndTextRecoverARowWithNoVisiblePanelEdges(int direction, bool numbered)
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(50)))
            {
                const int x = 300, y = 410;
                int neighbour = y + 90 * direction;
                // The first panel is visible. The other has the same colour
                // as the background, with only its symbol and lettering visible.
                TestDialogueButtonLocator.DrawChoice(frame, x, y, 30, true);
                if (numbered)
                {
                    Cv2.Circle(frame, new Point(x - 60, y), 16, Scalar.Black, -1);
                    Cv2.Circle(frame, new Point(x - 60, neighbour), 16, Scalar.Black, -1);
                }
                var point = new Point(x + 90, neighbour);
                Cv2.Circle(frame, new Point(x, neighbour), 15, Scalar.White, -1);
                Assert.IsNull(DialogueButtonLocator.Detect(frame).HitTest(point), "No text beside the symbol");
                Cv2.PutText(frame, "Take this path", new Point(x + 30, neighbour + 8),
                    HersheyFonts.HersheySimplex, 0.85, Scalar.White, 2);
                var layout = DialogueButtonLocator.Detect(frame);
                var row = layout.HitTest(point);
                Assert.IsNotNull(row);
                Assert.IsTrue(row.Paired);
                Assert.AreSame(row, layout.HitTest(new Point(x + 350, neighbour)));
                Assert.AreEqual(layout.HitTest(new Point(x, y)).Text.Left, row.Text.Left);
                if (numbered)
                {
                    var badge = new Point(x - 60, neighbour);
                    Assert.AreSame(row, layout.HitTest(badge));
                    Cv2.Circle(frame, badge, 16, Scalar.All(50), -1);
                    Assert.IsNull(DialogueButtonLocator.Detect(frame).HitTest(point), "Missing second marker");
                }
            }
        }

        [TestMethod]
        public void PartialEdgesNeedASecondRowOrADistinctMarker()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(45)))
            {
                void DrawFragment(int y)
                {
                    Cv2.Rectangle(frame, new Rect(380, y - 49, 132, 19), Scalar.All(100), -1);
                    Cv2.Rectangle(frame, new Rect(380, y + 30, 132, 19), Scalar.All(100), -1);
                    Cv2.Circle(frame, new Point(400, y), 15, Scalar.White, -1);
                    Cv2.PutText(frame, "Some text", new Point(430, y + 8),
                        HersheyFonts.HersheySimplex, 0.9, Scalar.White, 2);
                }
                var point = new Point(480, 400);
                DrawFragment(400);
                Assert.IsNull(DialogueButtonLocator.Detect(frame).HitTest(point));
                DrawFragment(500);
                var row = DialogueButtonLocator.Detect(frame).HitTest(point);
                Assert.IsNotNull(row);
                Assert.IsTrue(row.Paired);
            }
        }

        [TestMethod]
        public void ASharedDividerCannotSkipAnEarlierPunctuationMarkOrCutTheFirstStroke()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(128)))
            {
                TestDialogueButtonLocator.DrawChoice(frame, 500, 400, 30, false);
                TestDialogueButtonLocator.DrawChoice(frame, 516, 480, 30, false);
                // The wider indent of the second row falls in the blank behind
                // the first row's punctuation or inside the start of a word.
                Cv2.Rectangle(frame, new Rect(523, 394, 4, 6), Scalar.White, -1);
                Cv2.Line(frame, new Point(529, 409), new Point(540, 409), Scalar.White, 2);
                var layout = DialogueButtonLocator.Detect(frame);
                var first = layout.HitTest(new Point(600, 400));
                var second = layout.HitTest(new Point(600, 480));
                Assert.IsTrue(first.Paired && second.Paired);
                Assert.IsTrue(first.Text.Left > 515 && first.Text.Left <= 523);
                Assert.IsTrue(second.Text.Left > 531 && second.Text.Left <= 546);
            }
        }

        [TestMethod]
        public void ContinuousInkPastTheSearchLimitIsIncludedAndClickable()
        {
            using (var frame = new Mat(720, 1920, MatType.CV_8UC1, Scalar.All(128)))
            {
                const int x = 160, y = 200, tail = 1290;
                Cv2.Rectangle(frame, new Rect(x - 20, y - 20, 1180, 40), Scalar.All(45), -1);
                Cv2.Circle(frame, new Point(x, y), 10, Scalar.White, -1);
                Cv2.PutText(frame, "A long sentence", new Point(x + 20, y + 5),
                    HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
                Cv2.Line(frame, new Point(x + 20, y + 10), new Point(tail, y + 10), Scalar.White, 2);
                var layout = DialogueButtonLocator.Detect(frame);
                var row = layout.HitTest(new Point(x, y));
                Assert.IsNotNull(row);
                Assert.IsTrue(row.Text.Right > tail);
                Assert.AreSame(row, layout.HitTest(new Point(tail, y)));
            }
        }

        [TestMethod]
        public void SingleLongOptionPreservesEveryPixelOfConnectedLettering()
        {
            using (var frame = new Mat(720, 1280, MatType.CV_8UC1, Scalar.All(128)))
            using (var ink = new Mat(frame.Size(), MatType.CV_8UC1, Scalar.Black))
            {
                var bar = new Rect(200, 400, 648, 48);
                const int y = 424;
                Cv2.Rectangle(frame, bar, Scalar.All(45), -1);
                Cv2.Circle(frame, new Point(224, y), 12, Scalar.White, -1);
                // A connected underline reaches the final stroke near the end of the panel.
                Cv2.PutText(ink, "Continue along the road to the station", new Point(248, y + 8),
                    HersheyFonts.HersheySimplex, 0.85, Scalar.White, 2);
                Cv2.Line(ink, new Point(248, y + 8), new Point(bar.Right - 8, y + 8), Scalar.White, 2);
                Cv2.Line(ink, new Point(bar.Right - 8, y + 8), new Point(bar.Right - 8, y - 10), Scalar.White, 2);
                Cv2.Add(frame, ink, frame);

                Rect text = CheckRow(frame, y, 224, 254, 490, 730, bar.Right - 10);
                Assert.IsTrue(text.Left > 236);
                using (var included = new Mat(ink, text))
                    Assert.AreEqual(Cv2.CountNonZero(ink), Cv2.CountNonZero(included));
            }
        }
    }
}
