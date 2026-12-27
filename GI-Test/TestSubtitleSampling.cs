using System;
using System.Collections.Generic;
using GI_Subtitles.Models;
using GI_Subtitles.Core.Overlay;
using GI_Subtitles.Services.Translation;
using GI_Subtitles.Services.Video;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;

namespace GI_Test
{
    [TestClass]
    public class TestSubtitleSampling
    {
        [TestMethod]
        public void SamplingUsesPresentationTimeAndDoesNotAccumulateRoundingError()
        {
            foreach (double fps in new[] { 60, 30, 29.97, 23.976 })
            {
                var clock = new VideoProcessor.SampleClock(fps, 5);
                int samples = 0;
                for (int i = 0; i < fps * 1000; i++)
                {
                    if (!clock.Advance(i / fps, out double time)) continue;
                    Assert.AreEqual(samples++ / 5.0, time, 1 / fps);
                }
                Assert.AreEqual(5000, samples);
            }
            var fast = new VideoProcessor.SampleClock(24, 100);
            for (int i = 0; i < 24; i++) Assert.IsTrue(fast.Advance(i / 24.0, out _));
        }

        [TestMethod]
        public void VariableFrameRateSamplesBothHalvesEquallyAndHandlesStaleTimestamps()
        {
            var clock = new VideoProcessor.SampleClock(30, 5);
            int samples = 0;
            foreach (int fps in new[] { 15, 45 })
            {
                for (int i = 0; i < 60 * fps; i++)
                {
                    double pts = (fps == 15 ? 0 : 60) + i / (double)fps;
                    if (!clock.Advance(pts, out double time)) continue;
                    Assert.AreEqual(samples++ * 0.2, time, 1e-6);
                }
                Assert.AreEqual(fps == 15 ? 300 : 600, samples);
            }
            clock = new VideoProcessor.SampleClock(30, 30);
            Assert.IsTrue(clock.Advance(1.6, out _));
            Assert.IsTrue(clock.Advance(1.6, out double repeated));
            Assert.AreEqual(1.6 + 1.0 / 30, repeated, 1e-6);
            Assert.IsTrue(clock.Advance(0, out double missing));
            Assert.IsTrue(missing > repeated);
            Assert.IsTrue(clock.Advance(1.8, out double resumed));
            Assert.AreEqual(1.8, resumed, 1e-6);
        }

        [TestMethod]
        public void TypewriterGrowthKeepsCompleteFrameThroughWhiteFlash()
        {
            using (var segment = new VideoProcessor.SubtitleSegment())
            using (var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.Black))
            {
                int flushes = 0;
                Action<double> flush = end =>
                {
                    Assert.AreEqual(4.2, end, 0.001);
                    Assert.AreEqual(0.2, segment.Start, 0.001);
                    Assert.AreEqual(20, segment.FrameCount);
                    segment.Recognize(candidate =>
                    {
                        Assert.AreEqual(1000.0, Cv2.Sum(candidate).Val0 / 255, 0.001);
                        return new SrtEntry { Text = "Complete dialogue" };
                    }, false, () => Assert.Fail("Unexpected retry"));
                    flushes++;
                };
                segment.Accept(frame, 0, flush);
                for (int i = 1; i <= 20; i++)
                {
                    Cv2.Rectangle(frame, new Rect(0, 0, 5 * i, 10), Scalar.White, -1);
                    segment.Accept(frame, i / 5.0, flush);
                }
                frame.SetTo(Scalar.White);
                segment.Accept(frame, 4.2, flush);
                Assert.AreEqual(1, flushes);
            }
        }

        [TestMethod]
        public void EqualInkDifferentTextSplitsAndRetryUsesDistinctFrame()
        {
            using (var segment = new VideoProcessor.SubtitleSegment())
            using (var frame = new Mat(100, 200, MatType.CV_8UC3, Scalar.Black))
            {
                int calls = 0, retries = 0;
                Action<double> flush = end =>
                {
                    Assert.AreEqual(0.4, end, 0.001);
                    var entry = segment.Recognize(candidate =>
                    {
                        calls++;
                        if (calls == 1) return null;
                        Assert.AreEqual(100.0, (double)candidate.At<Vec3b>(0, 0).Item0);
                        return new SrtEntry { Text = "Hello", OfficialText = "Hello" };
                    }, true, () => retries++);
                    Assert.AreEqual("Hello", entry.OfficialText);
                };
                Cv2.Rectangle(frame, new Rect(5, 5, 50, 10), Scalar.White, -1);
                segment.Accept(frame, 0, flush);
                Cv2.Rectangle(frame, new Rect(0, 0, 2, 2), Scalar.All(100), -1);
                segment.Accept(frame, 0.2, flush);
                frame.SetTo(Scalar.Black);
                Cv2.Rectangle(frame, new Rect(80, 5, 50, 10), Scalar.White, -1);
                segment.Accept(frame, 0.4, flush);
                Assert.AreEqual(2, calls);
                Assert.AreEqual(1, retries);
            }
        }

        [TestMethod]
        public void AdjacentSpeakerIsExtendedButLaterRepeatIsSeparate()
        {
            var rows = new List<SrtEntry>();
            VideoProcessor.AddOrMerge(rows, new SrtEntry { Text = "Paimon", EndTime = TimeSpan.FromSeconds(0.4) });
            VideoProcessor.AddOrMerge(rows, new SrtEntry { Text = "Paimon\nWell...", StartTime = TimeSpan.FromSeconds(0.4), EndTime = TimeSpan.FromSeconds(4) });
            Assert.AreEqual(1, rows.Count);
            Assert.AreEqual(TimeSpan.Zero, rows[0].StartTime);
            VideoProcessor.AddOrMerge(rows, new SrtEntry { Text = "Paimon\nWell...", StartTime = TimeSpan.FromSeconds(9), EndTime = TimeSpan.FromSeconds(11) });
            Assert.AreEqual(2, rows.Count);
            Assert.AreEqual(4.0, rows[0].EndTime.TotalSeconds);
        }

        [TestMethod]
        public void HudIsRejectedButShortAndKoreanDialogueSurvive()
        {
            Assert.IsNull(VideoProcessor.Recognized("97%\nLv.100\n19553/19553", null));
            Assert.AreEqual("네", VideoProcessor.Recognized("네", null).Text);
            Assert.AreEqual("OK!", VideoProcessor.Recognized("OK!", null).Text);
        }

        [TestMethod]
        public void TypewriterPrefixWaitsThenSettledFrameIsRecognized()
        {
            using (var last = new Mat(100, 100, MatType.CV_8UC1, Scalar.Black))
            using (var previous = last.Clone())
            using (var current = last.Clone())
            {
                Cv2.Rectangle(previous, new Rect(0, 0, 8, 10), Scalar.White, -1);
                Cv2.Rectangle(current, new Rect(0, 0, 14, 10), Scalar.White, -1);
                var pending = MainWindow.DecidePairFrame(current, false, previous, last, 0.01, 0, 1,
                    out _, out _, out string decision, out _, out _);
                Assert.AreEqual("wait-stable", decision);
                Assert.IsFalse(pending.Changed || pending.Stable);
                var confirmed = MainWindow.DecidePairFrame(current, false, current, last, 0.01, 0, 2,
                    out _, out _, out decision, out _, out _);
                Assert.AreEqual("queue-ocr", decision);
                Assert.IsTrue(confirmed.Changed && confirmed.Stable);
            }
        }

        [TestMethod]
        public void ProvisionalLineMustMatchBodyWithoutCountingSpeaker()
        {
            const string body = "The last train leaves the station at midnight, so get ready for the journey.";
            const string shortLine = "Yeah, yeah, let's go.";
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { body, "long" }, { shortLine, "short" }
            }, "EN");
            Assert.IsFalse(MainWindow.CanApplySubtitleMatch(
                "Transport Bureau Conductor\nThe last", body, matcher, false));
            Assert.IsFalse(MainWindow.CanApplySubtitleMatch("Yeah, yeah", shortLine, matcher, false));
            Assert.IsTrue(MainWindow.CanApplySubtitleMatch(
                "Conductor\nThe last train leaves the station at midnight", body, matcher, false));
            Assert.IsFalse(MainWindow.CanApplySubtitleMatch(
                "Conductor\nThe last train leaves another station at midnight", body, matcher, false));
        }

        private sealed class IntervalStore : IOcrIntervalStore
        {
            public int Read(int defaultValue) => defaultValue;
            public void Write(int milliseconds) => throw new InvalidOperationException();
        }

        [TestMethod]
        public void ResettingLanguagePackRequeuesUnchangedFramesInEveryRegion()
        {
            using (var frame = new Mat(60, 240, MatType.CV_8UC1, Scalar.Black))
            {
                Cv2.Rectangle(frame, new Rect(20, 20, 60, 18), Scalar.White, -1);
                var baselines = new List<Mat> { frame.Clone(), frame.Clone() };
                var pending = new HashSet<int> { 1 };
                using (var inFlight = baselines[0].Clone())
                {
                    PairFrameSample Sample(int index) => MainWindow.DecidePairFrame(frame, false, frame,
                        baselines[index], 0.01, 0, 1, out _, out _, out _, out _, out _, pending.Contains(index));
                    Assert.IsFalse(Sample(0).Changed);
                    Assert.IsFalse(Sample(1).Changed);
                    MainWindow.ClearOcrBaselines(baselines, pending);
                    Assert.IsEmpty(pending);
                    Assert.IsTrue(Sample(0).Changed && Sample(0).Stable);
                    Assert.IsTrue(Sample(1).Changed && Sample(1).Stable);
                    Assert.AreEqual(Cv2.CountNonZero(frame), Cv2.CountNonZero(inFlight));
                }
            }
        }

        [TestMethod]
        public void PausedPrefixSkipsIdenticalFramesButRechecksASmallSuffix()
        {
            using (var prefix = new Mat(100, 100, MatType.CV_8UC1, Scalar.Black))
            using (var current = prefix.Clone())
            {
                Cv2.Rectangle(prefix, new Rect(0, 20, 50, 20), Scalar.White, -1);
                prefix.CopyTo(current);
                var unchanged = MainWindow.DecidePairFrame(current, false, prefix, prefix, 0.01, 0, 1,
                    out _, out _, out _, out _, out _, waitingForText: true);
                Assert.IsFalse(unchanged.Changed);
                Cv2.Rectangle(current, new Rect(54, 20, 5, 10), Scalar.White, -1);
                var appended = MainWindow.DecidePairFrame(current, false, prefix, prefix, 0.01, 0, 2,
                    out _, out _, out _, out _, out _, waitingForText: true);
                Assert.IsTrue(appended.Changed && appended.Stable);
                var ordinary = MainWindow.DecidePairFrame(current, false, prefix, prefix, 0.01, 0, 2,
                    out _, out _, out _, out _, out _);
                Assert.IsFalse(ordinary.Changed);
            }
        }

        [TestMethod]
        public void SharedPrefixWaitsThroughCachedPauseThenSpeaksTheDistinctLineOnce()
        {
            const string prefix = "The train is about to depart from the station";
            const string actual = prefix + " so please step away from the doors.";
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { prefix + " so please board at once.", "请上车" },
                { actual, "请远离车门" }
            }, "EN");
            DateTime clock = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var session = new LiveOverlaySession(new IntervalStore(), () => clock);
            session.SetCapture(0, new OverlayRect(0, 0, 100, 100));
            session.SetDisplay(0, new OverlayRect(0, 120, 100, 100));
            session.StartRecognition();

            void Replay(string ocr, bool stable)
            {
                session.Beat(stable ? PairFrameSample.ChangedAndStable() : PairFrameSample.ChangedWhileUnstable());
                Assert.AreEqual(0, session.BusyOcrSlot);
                Assert.IsTrue(MainWindow.TryMatchOcrText(session, matcher, false, ocr,
                    out string header, out string body, out string key, out string original, 0));
                if (MainWindow.CanApplySubtitleMatch(ocr, key, matcher, stable))
                    session.CompleteOcr(false, body, header, ocr, original);
                else
                    session.CompleteOcr(false, ocrText: ocr, matchMiss: true);
                clock = clock.AddMilliseconds(session.EngineOcrIntervalMs);
            }

            Replay(prefix, false);
            Assert.IsNull(session.TakeVoicePlayRequest());
            Replay(prefix, true);
            Assert.IsNull(session.TakeVoicePlayRequest());
            Assert.IsFalse(session.PairBodies[0].Visible);
            Replay(prefix + " so please step", false);
            Assert.AreEqual("请远离车门", session.PairBodies[0].Content);
            Assert.IsNotNull(session.TakeVoicePlayRequest());
            Replay(actual, true);
            Assert.IsNull(session.TakeVoicePlayRequest());
            Assert.AreEqual(1, session.PairBodies[0].RecognitionOrder);
        }

        [TestMethod]
        public void LiveReplayOnlyUpdatesVisibleTranslationAfterConfirmation()
        {
            DateTime clock = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var session = new LiveOverlaySession(new IntervalStore(), () => clock);
            session.SetCapture(0, new OverlayRect(0, 0, 100, 100));
            session.SetDisplay(0, new OverlayRect(0, 120, 100, 100));
            session.StartRecognition();
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { "Yeah, yeah", "好吧。" },
                { "Yeah, yeah, of course!", "是啊，当然！" }
            }, "EN");
            using (var last = new Mat(100, 100, MatType.CV_8UC1, Scalar.Black))
            using (var previous = last.Clone())
            using (var current = last.Clone())
            {
                Cv2.Rectangle(previous, new Rect(0, 0, 11, 10), Scalar.White, -1);
                Cv2.Rectangle(current, new Rect(0, 0, 14, 10), Scalar.White, -1);
                foreach (string ocr in new[] { "Yeah, yeah", "Yeah, yeah, of course!" })
                {
                    var sample = MainWindow.DecidePairFrame(current, false, previous, last, 0.01, 0, 1,
                        out _, out _, out _, out _, out _);
                    session.Beat(sample);
                    Assert.AreEqual(0, session.BusyOcrSlot);
                    Assert.IsTrue(MainWindow.TryMatchOcrText(session, matcher, false, ocr,
                        out string header, out string body, out string key, out string original, 0));
                    bool accepted = MainWindow.CanApplySubtitleMatch(ocr, key, matcher, sample.Stable);
                    session.CompleteOcr(false, body, header, ocr, original, !accepted);
                    if (ocr == "Yeah, yeah")
                        Assert.IsFalse(session.PairBodies[0].Visible);
                    current.CopyTo(previous);
                    clock = clock.AddMilliseconds(400);
                }
                Assert.IsTrue(session.PairBodies[0].Visible);
                Assert.AreEqual("是啊，当然！", session.PairBodies[0].Content);
                Assert.AreEqual(1, session.PairBodies[0].RecognitionOrder);
            }
        }

        [TestMethod]
        public void LiveSamplingTriggersOnAccumulatedChanges()
        {
            using (var last = new Mat(100, 100, MatType.CV_8UC1, Scalar.Black))
            using (var previous = last.Clone())
            using (var current = last.Clone())
            {
                // Existing glyphs form most of the line, but the cumulative delta crosses 1%.
                Cv2.Rectangle(last, new Rect(0, 20, 50, 20), Scalar.White, -1);
                last.CopyTo(previous);
                last.CopyTo(current);
                Cv2.Rectangle(previous, new Rect(0, 0, 8, 10), Scalar.White, -1);
                Cv2.Rectangle(current, new Rect(0, 0, 14, 10), Scalar.White, -1);
                var sample = MainWindow.DecidePairFrame(current, false, previous, last, 0.01, 0, 1,
                    out _, out _, out string decision, out _, out _);
                Assert.AreEqual("queue-ocr", decision);
                Assert.IsTrue(sample.Changed && sample.Stable);
            }
        }
    }
}
