using System.Collections.Generic;
using GI_Subtitles.Services.OCR;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;
using PaddleOCRSharp;

namespace GI_Test
{
    [TestClass]
    public class TestDialogueChoiceTracker
    {
        private static readonly Point First = new Point(1320, 500);
        private static readonly Point Second = new Point(1550, 590);
        private static readonly Point Away = new Point(200, 600);

        private static Mat Frame(bool choices = true, bool highlight = false)
        {
            var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(128));
            if (choices)
            {
                TestDialogueButtonLocator.DrawChoice(frame, 1200, 500, 30, highlight);
                TestDialogueButtonLocator.DrawChoice(frame, 1200, 590, 30, false);
            }
            return frame;
        }

        private static Mat TicketFrame(int count, bool highlight = false)
        {
            var frame = Frame(highlight: highlight);
            Cv2.Rectangle(frame, new Rect(1225, 474, 375, 52), Scalar.All(highlight ? 230 : 50), -1);
            Cv2.PutText(frame, $"Give me {count} tickets", new Point(1230, 508),
                HersheyFonts.HersheySimplex, 0.78, Scalar.All(highlight ? 60 : 240), 2);
            return frame;
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void OneDigitChangesTheTargetEvenWhenClickingDuringHoverGrace(bool clickImmediately)
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(TicketFrame(10), 100, First);
                var old = tracker.Current(First, 270);
                Assert.IsNotNull(old);
                old.Translation = "10 tickets";
                old.VoiceKey = "Give me 10 tickets";
                old.Readable = true;

                tracker.Observe(TicketFrame(20), 300, First);
                Assert.AreSame(old, tracker.Current(First, 310), "A single bad frame retains the preview.");
                if (!clickImmediately)
                {
                    tracker.Observe(TicketFrame(20), 420, First);
                    tracker.Observe(TicketFrame(20), 540, First);
                    var next = tracker.Current(First, 620);
                    Assert.IsNotNull(next);
                    Assert.AreNotSame(old, next);
                    Assert.IsNull(next.Translation);
                }

                int down = clickImmediately ? 315 : 635;
                tracker.Press(First, down);
                tracker.Release(First, down + 5);
                var choice = tracker.Current(First, down + 10);
                Assert.IsNotNull(choice);
                Assert.AreNotSame(old, choice);
                Assert.IsNull(choice.VoiceKey);
                Assert.IsFalse(choice.Readable);
                choice.Translation = "20 tickets";
                choice.VoiceKey = "Give me 20 tickets";
                choice.Readable = true;
                tracker.Observe(Frame(false), down + 65, First);
                tracker.Observe(Frame(false), down + 145, First);
                Assert.IsTrue(tracker.Confirmed);
                Assert.AreSame(choice, tracker.Current(First, down + 165));
            }
        }

        [TestMethod]
        public void ChangedDigitConfirmsClickedRowWhileInvertedTextDoesNot()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(TicketFrame(10), 100, First);
                tracker.Press(First, 120);
                tracker.Release(First, 140);
                var choice = tracker.Current(First, 150);
                Assert.IsNotNull(choice);
                tracker.Observe(TicketFrame(10, true), 170, First);
                tracker.Observe(TicketFrame(10, true), 250, First);
                Assert.IsFalse(tracker.Confirmed);
                tracker.Observe(TicketFrame(20), 330, First);
                Assert.IsFalse(tracker.Confirmed);
                tracker.Observe(TicketFrame(20), 410, First);
                Assert.IsTrue(tracker.Confirmed);
                Assert.AreSame(choice, tracker.Current(First, 420));
            }
        }

        [TestMethod]
        public void PassingOverNeverTranslatesAndReturningReusesCachedTranslation()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                Assert.IsNull(tracker.Current(First, 250));
                Assert.IsNull(tracker.Current(Away, 270));
                tracker.Observe(Frame(), 300, First);
                var first = tracker.Current(First, 470);
                Assert.IsNotNull(first);
                first.Translation = "第一项";
                tracker.Observe(Frame(), 480, Second);
                Assert.IsNull(tracker.Current(Second, 500));
                var second = tracker.Current(Second, 650);
                Assert.IsNotNull(second);
                Assert.AreNotSame(first, second);
                tracker.Observe(Frame(), 700, First);
                Assert.AreSame(first, tracker.Current(First, 870));
                Assert.AreEqual("第一项", tracker.Current(First, 870).Translation);
                tracker.Observe(Frame(false), 900, First);
                tracker.Observe(Frame(false), 1000, First);
                Assert.IsNull(tracker.Current(First, 1000));
                Assert.IsFalse(tracker.Confirmed);
            }
        }

        [TestMethod]
        public void ContinuousMotionThroughTranslucentButtonDoesNotRestartHoverOrOcr()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                DialogueChoiceTracker.Target original = null;
                int probes = 0;
                for (int time = 0; time <= 6000; time += 40)
                {
                    var target = tracker.Current(First, time);
                    if (tracker.ShouldCapture(First, time))
                    {
                        var frame = Frame();
                        // Scenery crossing the unused part of the text crop can
                        // produce long Canny edges even through a dim panel.
                        int x = 1430 + (++probes * 19) % 120;
                        Cv2.Rectangle(frame, new Rect(x, 478, 21, 44), Scalar.All(115), -1);
                        tracker.Observe(frame, time, First);
                        target = tracker.Current(First, time);
                    }
                    if (time < DialogueChoiceTracker.HoverMs) continue;
                    Assert.IsNotNull(target, $"Preview lost at {time}");
                    if (original == null)
                    {
                        original = target;
                        original.Translation = "Preview";
                    }
                    Assert.AreSame(original, target, $"Repeated OCR at {time}");
                }
                Assert.IsTrue(probes > 1 && probes <= 20);
                Assert.IsNull(tracker.Current(Second, 6040));
                Assert.IsFalse(tracker.ShouldCapture(Second, 6040));
                Assert.IsTrue(tracker.ShouldCapture(Second, 6120));
            }
        }

        [TestMethod]
        public void DimTextRemainsVisibleAndCannotConfirmAnUnchangedButton()
        {
            using (var tracker = new DialogueChoiceTracker())
            using (var source = Frame())
            using (var dim = new Mat())
            {
                var layout = DialogueButtonLocator.Detect(source);
                source.ConvertTo(dim, source.Type(), 0.32, 34);
                tracker.Observe(dim.Clone(), 100, First, layout);
                var original = tracker.Current(First, 270);
                Assert.IsNotNull(original);
                original.Translation = "Preview";
                foreach (int time in new[] { 420, 740 })
                {
                    dim.ConvertTo(dim, dim.Type(), 1, 2);
                    tracker.Observe(dim.Clone(), time, First, layout);
                    Assert.AreSame(original, tracker.Current(First, time));
                }
                Assert.IsTrue(tracker.Press(First, 800));
                tracker.Release(First, 820);
                tracker.Observe(dim.Clone(), 900, First, layout);
                tracker.Observe(dim.Clone(), 1020, First, layout);
                Assert.IsFalse(tracker.Confirmed);
                tracker.Observe(Frame(false), 1140, First);
                tracker.Observe(Frame(false), 1260, First);
                Assert.IsTrue(tracker.Confirmed);
            }
        }

        [TestMethod]
        public void LeavingTheCaptureAreaInvalidatesOldClicksButNotPendingConfirmation()
        {
            var outside = new Point(-1, -1);
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                Assert.IsNull(tracker.Current(outside, 280));
                Assert.IsFalse(tracker.ShouldCapture(outside, 280));
                Assert.IsFalse(tracker.Press(First, 400));
                tracker.Observe(Frame(), 500, First);
                Assert.IsTrue(tracker.Press(First, 700));
                tracker.Release(First, 730);
                Assert.IsTrue(tracker.ShouldCapture(outside, 760));
                tracker.Observe(Frame(false), 760, outside);
                Assert.IsTrue(tracker.ShouldCapture(outside, 880));
                tracker.Observe(Frame(false), 880, outside);
                Assert.IsTrue(tracker.Confirmed);
                Assert.IsFalse(tracker.ShouldCapture(outside, 1000));
            }
        }

        [TestMethod]
        public void ReadableMissRetriesOnlyOnceOnChangedPixels()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                var target = tracker.Current(First, 260);
                target.Readable = true;
                tracker.Observe(Frame(), 420, First);
                Assert.IsFalse(target.NeedsOcr);
                tracker.Observe(Frame(highlight: true), 740, First);
                Assert.AreSame(target, tracker.Current(First, 740));
                Assert.IsTrue(target.NeedsOcr, "Retry with the new highlighted image.");
                using (var image = target.CopyForOcr())
                    Assert.IsTrue(Cv2.Mean(image).Val0 > 128);
                // Even a failed retry keeps the previous readable observation.
                tracker.Observe(Frame(), 1060, First);
                Assert.AreSame(target, tracker.Current(First, 1060));
                Assert.IsTrue(target.Readable);
                Assert.IsFalse(target.NeedsOcr, "A dictionary miss must not loop.");
            }
        }

        [TestMethod]
        public void StationaryHoverSurvivesRepeatedMissingIconsTintAndSingleFrameLoss()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                var original = tracker.Current(First, 270);
                Assert.IsNotNull(original);
                original.Translation = "Preview";
                for (int i = 0; i < 24; i++)
                {
                    int time = 300 + i * 120;
                    var frame = Frame(i % 6 != 1, i % 6 == 3);
                    if (i % 6 >= 4)
                        Cv2.Rectangle(frame, new Rect(1150, 464, 70, 72), Scalar.All(128), -1);
                    tracker.Observe(frame, time, First);
                    for (int tick = 0; tick < 120; tick += 40)
                        Assert.AreSame(original, tracker.Current(First, time + tick), $"sample {i} tick {tick}");
                    Assert.IsFalse(tracker.Confirmed);
                }
                tracker.Observe(Frame(false), 3200, First);
                Assert.AreSame(original, tracker.Current(First, 3210));
                tracker.Observe(Frame(false), 3320, First);
                Assert.IsNull(tracker.Current(First, 3320));
            }
        }

        [TestMethod]
        public void PixelJitterPreservesOcrInFlightAndPointerExitStillClearsImmediately()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                var target = tracker.Current(First, 270);
                Assert.IsNotNull(target);
                for (int offset = -1; offset <= 1; offset++)
                {
                    int time = 450 + offset * 120;
                    var frame = Frame(false);
                    TestDialogueButtonLocator.DrawChoice(frame, 1200 + offset, 500 - offset, 30, false);
                    tracker.Observe(frame, time, First);
                    Assert.AreSame(target, tracker.Current(First, time));
                }
                target.Translation = "Preview";
                tracker.Observe(Frame(false), 700, First);
                Assert.AreSame(target, tracker.Current(First, 720));
                Assert.IsNull(tracker.Current(Second, 730));
                tracker.Observe(Frame(), 800, Second);
                Assert.IsNull(tracker.Current(Second, 900));
                Assert.AreNotSame(target, tracker.Current(Second, 980));
                Assert.IsNotNull(tracker.Current(Second, 980));
            }
        }

        [TestMethod]
        public void SamePositionNewMenuReplacesOldTranslationWithoutMovingMouse()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                var old = tracker.Current(First, 270);
                old.Translation = "Old";
                foreach (int time in new[] { 300, 420 })
                {
                    var frame = Frame();
                    Cv2.Rectangle(frame, new Rect(1225, 474, 375, 52), Scalar.All(50), -1);
                    Cv2.PutText(frame, "Next menu", new Point(1230, 510), HersheyFonts.HersheySimplex, 0.9, Scalar.White, 2);
                    tracker.Observe(frame, time, First);
                }
                Assert.IsNull(tracker.Current(First, 450));
                var next = tracker.Current(First, 600);
                Assert.IsNotNull(next);
                Assert.AreNotSame(old, next);
                Assert.IsNull(next.Translation);
                Assert.IsFalse(tracker.Confirmed);
            }
        }

        [TestMethod]
        public void PreviewGraceCannotAuthorizeAStaleOrMissingClickFrame()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                var target = tracker.Current(First, 270);
                target.Translation = "Preview";
                Assert.AreSame(target, tracker.Current(First, 800));
                tracker.Press(First, 810);
                tracker.Release(First, 830);
                tracker.Observe(Frame(false), 850, First);
                tracker.Observe(Frame(false), 970, First);
                Assert.IsFalse(tracker.Confirmed);
                tracker.Observe(Frame(), 1100, First);
                Assert.IsNotNull(tracker.Current(First, 1280));
                tracker.Observe(Frame(false), 1300, First);
                tracker.Press(First, 1310);
                tracker.Release(First, 1320);
                tracker.Observe(Frame(false), 1350, First);
                tracker.Observe(Frame(false), 1470, First);
                Assert.IsFalse(tracker.Confirmed);
                Assert.IsNull(tracker.Current(First, 1500));
                tracker.Observe(Frame(), 1600, First);
                Assert.IsNotNull(tracker.Current(First, 1800));
                Assert.IsNull(tracker.Current(First, 2700));
            }
        }

        [TestMethod]
        public void ClickOnVisuallyStableTextSurvivesHiddenIconAndOnlyConfirmsAfterSelection()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                var original = tracker.Current(First, 270);
                original.Translation = "Preview";
                var hidden = Frame();
                Cv2.Rectangle(hidden, new Rect(1150, 464, 70, 72), Scalar.All(128), -1);
                tracker.Observe(hidden, 300, First);
                tracker.Press(First, 310);
                tracker.Release(First, 330);
                Assert.AreSame(original, tracker.Current(First, 350));
                tracker.Observe(Frame(false), 370, Away);
                Assert.IsFalse(tracker.Confirmed);
                tracker.Observe(Frame(false), 490, Away);
                Assert.IsTrue(tracker.CanPlayConfirmedVoice);
                Assert.AreSame(original, tracker.Current(Away, 510));
            }
        }

        [TestMethod]
        public void FastClickBeforeDwellPinsCorrectRowAfterMouseMovesAndBeforeOcrCompletes()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                tracker.Press(Second, 115);
                tracker.Release(Second, 130);
                var target = tracker.Current(Away, 135);
                Assert.IsNotNull(target);
                Assert.IsTrue(target.Button.Contains(Second));
                Assert.IsFalse(target.Button.Contains(First));
                tracker.Observe(Frame(false), 160, Away);
                Assert.IsFalse(tracker.Confirmed);
                tracker.Observe(Frame(false), 250, Away);
                Assert.IsTrue(tracker.Confirmed);
                Assert.AreSame(target, tracker.Current(First, 700));
                Assert.IsFalse(target.Image.Empty());
            }
        }

        [TestMethod]
        public void FastClickUsesInFlightCaptureButNeverAnExpiredFrame()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Press(First, 800, captureInFlight: true);
                tracker.Release(First, 824);
                tracker.Observe(Frame(), 790, Away);
                Assert.IsNotNull(tracker.Current(Away, 830));
                tracker.Dispose();
                tracker.Press(First, 1600);
                tracker.Release(First, 1620);
                tracker.Observe(Frame(), 900, Away);
                tracker.Observe(Frame(false), 1640, Away);
                tracker.Observe(Frame(false), 1760, Away);
                Assert.IsFalse(tracker.Confirmed);
                Assert.IsNull(tracker.Current(Away, 1760));
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void MostRecentPreClickLayoutSupersedesCachedMenuWhenAnalysisFinishesLate(bool replaced)
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                var old = tracker.Current(First, 270);
                old.Translation = "Old";
                tracker.Press(First, 320);
                tracker.Release(First, 340);
                var newer = Frame(replaced);
                if (replaced)
                {
                    Cv2.Rectangle(newer, new Rect(1225, 474, 375, 52), Scalar.All(50), -1);
                    Cv2.PutText(newer, "Another menu", new Point(1230, 510),
                        HersheyFonts.HersheySimplex, 0.9, Scalar.White, 2);
                }
                tracker.Observe(newer, 310, Away, DialogueButtonLocator.Detect(newer));
                var latest = tracker.Current(Away, 350);
                Assert.AreNotSame(old, latest);
                Assert.AreEqual(replaced, latest != null);
                tracker.Observe(Frame(false), 380, Away);
                tracker.Observe(Frame(false), 490, Away);
                Assert.AreEqual(replaced, tracker.Confirmed);
                Assert.AreSame(latest, tracker.Current(Away, 500));
            }
        }

        [TestMethod]
        [DataRow(false, 250)]
        [DataRow(true, 250)]
        [DataRow(false, 210)]
        [DataRow(true, 210)]
        public void CaptureSpanningClickCannotEraseHitOrCountAsConfirmedDisappearance(bool deferredInput, int finished)
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, Away);
                // The disappearance can be timestamped on the same tick as the press.
                if (deferredInput) tracker.Observe(Frame(false), 200, Away, captureFinished: finished);
                tracker.Press(First, 210);
                tracker.Release(First, 225);
                if (!deferredInput) tracker.Observe(Frame(false), 200, Away, captureFinished: finished);
                var target = tracker.Current(Away, 260);
                Assert.IsNotNull(target);
                Assert.IsTrue(target.Button.Contains(First));
                tracker.Observe(Frame(false), 330, Away);
                Assert.IsFalse(tracker.Confirmed);
                tracker.Observe(Frame(false), 410, Away);
                Assert.IsTrue(tracker.Confirmed);
                Assert.AreSame(target, tracker.Current(Away, 415));
            }
        }

        [TestMethod]
        [DataRow(false, 200)]
        [DataRow(true, 200)]
        [DataRow(false, 215)]
        [DataRow(true, 215)]
        public void ShortOverlappingCaptureCanSupplyFirstHit(bool deferredInput, int started)
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(false), 100, Away);
                if (deferredInput) tracker.Observe(Frame(), started, Away, captureFinished: 235);
                tracker.Press(Second, 210, captureInFlight: !deferredInput);
                tracker.Release(Second, 225);
                if (!deferredInput) tracker.Observe(Frame(), started, Away, captureFinished: 235);
                Assert.IsTrue(tracker.Current(Away, 240).Button.Contains(Second));
                tracker.Observe(Frame(false), 310, Away);
                tracker.Observe(Frame(false), 390, Away);
                Assert.IsTrue(tracker.Confirmed);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void LateReleaseCannotSelectAMenuThatAppearedAfterTheClick(bool deferredPress)
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(false), 100, Away);
                if (!deferredPress) tracker.Press(Second, 210);
                tracker.Observe(Frame(), 230, Away, captureFinished: 235);
                if (deferredPress) tracker.Press(Second, 210);
                tracker.Release(Second, 225);
                Assert.IsNull(tracker.Current(Away, 240));
                tracker.Observe(Frame(false), 310, Away);
                tracker.Observe(Frame(false), 390, Away);
                Assert.IsFalse(tracker.Confirmed);
            }
        }

        [TestMethod]
        public void ExtraTapAfterDisappearancePreservesOriginalClickAndSubtitlePriority()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                tracker.Press(First, 160);
                tracker.Release(First, 170);
                var hit = tracker.Current(First, 180);
                Assert.IsNotNull(hit);
                tracker.Observe(Frame(false), 200, First);
                tracker.NoteSubtitleChanged(230);
                Assert.IsFalse(tracker.Press(First, 280));
                tracker.Release(First, 290);
                tracker.Observe(Frame(false), 310, First);
                Assert.IsTrue(tracker.Confirmed);
                Assert.AreSame(hit, tracker.Current(First, 320));
                Assert.IsFalse(tracker.CanPlayConfirmedVoice);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void RepeatedPressOnSameFrameKeepsReleaseButVisibleNewChoiceReplacesIt(bool differentRow)
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                tracker.Press(First, 160);
                tracker.Release(First, 170);
                Assert.IsFalse(tracker.Press(differentRow ? Second : First, 185));
                tracker.Release(Away, 195);
                Assert.IsTrue(tracker.Current(Away, 199).Button.Contains(First));
                tracker.Observe(Frame(), 210, Second);
                Assert.IsTrue(tracker.Press(Second, 240));
                tracker.Release(Second, 260);
                tracker.Observe(Frame(false), 310, Away);
                tracker.Observe(Frame(false), 400, Away);
                Assert.IsTrue(tracker.Confirmed);
                Assert.IsTrue(tracker.Current(Away, 410).Button.Contains(Second));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void CrossRowTapWithoutFreshCapturePreservesChoiceAndSubtitlePriority(bool captureSpansRelease)
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, Away);
                tracker.Press(First, 160);
                tracker.Release(First, 170);
                if (captureSpansRelease) tracker.Observe(Frame(), 165, Away, captureFinished: 175);
                tracker.NoteSubtitleChanged(180);
                Assert.IsFalse(tracker.Press(Second, 185));
                tracker.Release(Second, 195);
                tracker.Observe(Frame(false), 250, Away);
                tracker.Observe(Frame(false), 330, Away);
                Assert.IsTrue(tracker.Confirmed);
                Assert.IsTrue(tracker.Current(Away, 340).Button.Contains(First));
                Assert.IsFalse(tracker.CanPlayConfirmedVoice);
            }
        }

        [TestMethod]
        public void DeferredInputUsesFrameAtClickTimeAndNeverResurrectsClosedList()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, Away);
                tracker.Observe(Frame(false), 200, Away);
                tracker.Press(First, 160);
                Assert.IsNotNull(tracker.Current(Away, 240));
                tracker.Release(Second, 170); // A drag cancels the first hit.
                Assert.IsFalse(tracker.TrackingClick);
                tracker.Press(First, 280);
                tracker.Release(First, 290);
                tracker.Observe(Frame(false), 310, Away);
                tracker.Observe(Frame(false), 400, Away);
                Assert.IsFalse(tracker.Confirmed);
            }
        }

        [TestMethod]
        public void DragCancelHighlightAndAMissedFrameAreNotConfirmation()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                tracker.Press(First, 110);
                tracker.Release(Second, 150);
                Assert.IsFalse(tracker.TrackingClick);
                tracker.Press(First, 200);
                tracker.Release(First, 245);
                tracker.Observe(Frame(false), 280, First);
                tracker.Observe(Frame(true, true), 380, First);
                tracker.Observe(Frame(true, true), 480, First);
                Assert.IsFalse(tracker.Confirmed);
                tracker.Current(First, 1600);
                Assert.IsFalse(tracker.TrackingClick);
                tracker.Observe(Frame(false), 1650, First);
                tracker.Observe(Frame(false), 1750, First);
                Assert.IsFalse(tracker.Confirmed);
            }
        }

        [TestMethod]
        public void SamePositionDifferentMenuConfirmsOldChoice()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, First);
                tracker.Press(First, 110);
                tracker.Release(First, 130);
                foreach (int at in new[] { 160, 250 })
                {
                    var frame = Frame();
                    Cv2.Rectangle(frame, new Rect(1225, 474, 375, 52), Scalar.All(50), -1);
                    Cv2.PutText(frame, "Next menu", new Point(1230, 510), HersheyFonts.HersheySimplex, 0.9, Scalar.White, 2);
                    tracker.Observe(frame, at, First);
                }
                Assert.IsTrue(tracker.Confirmed);
            }
        }

        [TestMethod]
        public void NegativeMonitorOriginAndWindowCoordinatesMapToAnalysisPixels()
        {
            var client = new System.Drawing.Rectangle(-4100, -100, 3840, 2160);
            var area = new DialogueChoiceArea(client);
            var pairs = new GI_Subtitles.Core.Overlay.RegionPair[0];
            var local = area.Pointer(new System.Drawing.Point(-1000, 1080), pairs);
            Assert.AreEqual(Second, area.ToClient(new Rect(local.X, local.Y, 1, 1)).Location);
            Assert.AreEqual(new Point(-1, -1), area.Pointer(new System.Drawing.Point(0, 0), pairs));
        }

        [TestMethod]
        public void NewSubtitleInterruptsPlayingChoiceAndDiscardsQueuedChoice()
        {
            var queue = new MainWindow.SubtitleAudioQueue();
            var npc = new MainWindow.VoiceAudioSource { RequestLabel = "subtitle" };
            var choice = new MainWindow.VoiceAudioSource { RequestLabel = "dialogue-option" };
            var next = new MainWindow.VoiceAudioSource { RequestLabel = "subtitle" };
            Assert.IsTrue(queue.Schedule(npc));
            Assert.AreSame(npc, queue.Take());
            Assert.IsFalse(queue.Schedule(choice));
            Assert.IsTrue(queue.Schedule(next), "Start a new playback generation and drop the waiting choice.");
            Assert.AreSame(next, queue.Take());
            Assert.IsNull(queue.Take());
            Assert.IsFalse(queue.Active);

            Assert.IsTrue(queue.Schedule(choice));
            Assert.AreSame(choice, queue.Take());
            Assert.IsTrue(queue.Schedule(npc), "Interrupt an already playing choice.");
            Assert.AreSame(npc, queue.Take());
            Assert.IsTrue(queue.Schedule(next), "The newest subtitle also interrupts the previous subtitle.");
            Assert.AreSame(next, queue.Take());
            Assert.IsNull(queue.Take());
        }

        [TestMethod]
        public void NewSubtitleWinsDuringAudioPreparationAndLaterChoicesCanStillPlay()
        {
            var queue = new MainWindow.SubtitleAudioQueue();
            var npc = new MainWindow.VoiceAudioSource { RequestLabel = "subtitle" };
            var choice = new MainWindow.VoiceAudioSource { RequestLabel = "dialogue-option" };
            var later = new MainWindow.VoiceAudioSource { RequestLabel = "dialogue-option" };
            Assert.IsTrue(queue.Schedule(choice));
            Assert.IsTrue(queue.Schedule(npc));
            Assert.AreSame(npc, queue.Take());
            Assert.IsFalse(queue.Schedule(later));
            Assert.AreSame(later, queue.Take());
            Assert.IsNull(queue.Take());
        }

        [TestMethod]
        public void SubtitleAfterClickKeepsLateTranslationButSuppressesItsVoice()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, Away);
                tracker.Press(Second, 120);
                tracker.Release(Second, 140);
                tracker.Observe(Frame(false), 160, Away);
                tracker.NoteSubtitleChanged(175);
                tracker.Observe(Frame(false), 240, Away);
                Assert.IsTrue(tracker.Confirmed);
                Assert.IsNotNull(tracker.Current(Away, 350));
                Assert.IsFalse(tracker.CanPlayConfirmedVoice);
            }
        }

        [TestMethod]
        public void DelayedInputAndDelayedOcrUseTheOriginalClickTimeForVoicePriority()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(), 100, Away);
                tracker.NoteSubtitleChanged(145);
                tracker.Press(First, 110);
                tracker.Release(First, 130);
                tracker.Observe(Frame(false), 160, Away);
                tracker.Observe(Frame(false), 240, Away);
                Assert.IsTrue(tracker.Confirmed);
                Assert.IsFalse(tracker.CanPlayConfirmedVoice);

                tracker.Dispose();
                tracker.NoteSubtitleChanged(245);
                tracker.Observe(Frame(), 250, Away);
                tracker.Press(Second, 260);
                tracker.Release(Second, 270);
                tracker.Observe(Frame(false), 290, Away);
                tracker.Observe(Frame(false), 360, Away);
                Assert.IsTrue(tracker.CanPlayConfirmedVoice);
                tracker.NoteSubtitleChanged(400);
                Assert.IsFalse(tracker.CanPlayConfirmedVoice);
            }
        }

        [TestMethod]
        public void VeryShortClickCanUseFrameStartedDuringPress()
        {
            using (var tracker = new DialogueChoiceTracker())
            {
                tracker.Observe(Frame(false), 100, Away);
                tracker.Press(Second, 190, captureInFlight: true);
                tracker.Release(Second, 201);
                tracker.Observe(Frame(), 195, Away);
                var choice = tracker.Current(Away, 205);
                Assert.IsNotNull(choice);
                Assert.IsTrue(choice.Button.Contains(Second));
                tracker.Observe(Frame(false), 260, Away);
                tracker.Observe(Frame(false), 360, Away);
                Assert.IsTrue(tracker.Confirmed);
            }
        }

        [TestMethod]
        public void SplitRowOrdersFragmentsLeftToRightDespiteDifferentBoxHeights()
        {
            var result = new OCRResult();
            result.TextBlocks.Add(new TextBlock { Text = "busy.", Score = 0.90f, BoxPoints = new[]
                { new System.Drawing.PointF(180, 10), new System.Drawing.PointF(237, 42) } });
            result.TextBlocks.Add(new TextBlock { Text = "You always seem so", Score = 0.98f, BoxPoints = new[]
                { new System.Drawing.PointF(5, 12), new System.Drawing.PointF(172, 40) } });
            Assert.AreEqual("You always seem so busy.", MainWindow.ReadButtonLines(result));
        }

        [TestMethod]
        public void WrappedChoiceFormsOneOrderedMatchWithoutLowConfidenceNoise()
        {
            var result = new OCRResult { TextBlocks = new List<TextBlock>
            {
                new TextBlock { Text = "the Abyss?", Score = .95f, BoxPoints = new[] { new System.Drawing.PointF(0, 22) } },
                new TextBlock { Text = "noise", Score = .2f },
                new TextBlock { Text = "How do I purify", Score = .9f }
            }};
            Assert.AreEqual("How do I purify the Abyss?", MainWindow.ReadButtonLines(result));
        }
    }
}
