using System;
using System.Collections.Generic;
using GI_Subtitles.Models;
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
        public void SamplingUsesSourceRateAndDoesNotAccumulateRoundingError()
        {
            Assert.AreEqual(12L, VideoProcessor.SampleIndex(1, 60, 5));
            Assert.AreEqual(6L, VideoProcessor.SampleIndex(1, 30, 5));
            Assert.AreEqual(29970L, VideoProcessor.SampleIndex(5000, 29.97, 5));
            Assert.AreEqual(24L, VideoProcessor.SampleIndex(24, 24, 100));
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
        public void LiveSamplingTriggersOnAccumulatedChanges()
        {
            using (var last = new Mat(100, 100, MatType.CV_8UC1, Scalar.Black))
            using (var previous = last.Clone())
            using (var current = last.Clone())
            {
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
