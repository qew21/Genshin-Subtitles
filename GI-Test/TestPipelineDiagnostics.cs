using System;
using System.Diagnostics;
using System.Linq;
using GI_Subtitles.Core.Overlay;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace GI_Test
{
    [TestClass]
    public class TestPipelineDiagnostics
    {
        [TestMethod]
        public void RingBuffer_IsBounded_AndSnapshotKeepsSampleCorrelation()
        {
            var buffer = new PipelineDiagnostics();
            for (int i = 0; i < 300; i++) buffer.Record(new PipelineDiagnosticRecord { Kind = "ocr", Id = i, SampleId = i / 2, Outcome = "stale-discarded" });
            var snapshot = buffer.Snapshot();
            Assert.AreEqual(256, snapshot.Length);
            Assert.AreEqual(44L, snapshot.First().Id);
            Assert.AreEqual(149L, snapshot.Last().SampleId);
            buffer.Record(new PipelineDiagnosticRecord { Id = 301 });
            Assert.AreEqual(299L, snapshot.Last().Id);
            string json = JsonConvert.SerializeObject(snapshot);
            Assert.IsTrue(json.Contains("stale-discarded"));
            Assert.IsFalse(json.Contains("RecognizedText"));
        }

        [TestMethod]
        public void LargestStage_DistinguishesCaptureOcrMatchAndUiDelay()
        {
            var record = new PipelineDiagnosticRecord { CaptureMs = 15, OcrMs = 100, MatchMs = 5 };
            Assert.AreEqual("ocr", record.LargestMeasuredStage);
            record.CaptureMs = 200;
            Assert.AreEqual("capture", record.LargestMeasuredStage);
            record.MatchMs = 300;
            Assert.AreEqual("match", record.LargestMeasuredStage);
            record.UiWaitMs = 400;
            Assert.AreEqual("ui-wait", record.LargestMeasuredStage);
        }

        [TestMethod]
        public void CpuWindow_SeparatesElapsedTimeFromCpuAndExcludesCachedOcr()
        {
            long start = Stopwatch.Frequency;
            var window = new PipelineCpuWindow("Game", 7, true, start, TimeSpan.FromSeconds(5));
            Assert.IsFalse(window.Due(start + 10L * Stopwatch.Frequency - 1));
            Assert.IsTrue(window.Due(start + 10L * Stopwatch.Frequency));
            Assert.IsTrue(window.Matches("Game", 7, true));
            Assert.IsFalse(window.Matches("Game", 8, true));
            Assert.IsFalse(window.Matches("Game", 7, false));
            Assert.IsFalse(window.Matches("Other", 7, true));

            var buffer = new PipelineDiagnostics { Observer = window.Observe };
            buffer.Record(new PipelineDiagnosticRecord { Game = "Game", Epoch = 7, Kind = "sampling", Captures = 2, CaptureMs = 8 });
            buffer.Record(new PipelineDiagnosticRecord { Game = "Game", Epoch = 7, Kind = "ocr", Source = "exact-image-cache", TotalMs = 8 });
            buffer.Record(new PipelineDiagnosticRecord { Game = "Game", Epoch = 6, Kind = "ocr", OcrMs = 999 });
            for (int i = 0; i < 3; i++)
                buffer.Record(new PipelineDiagnosticRecord { Game = "Game", Epoch = 7, Kind = "ocr", OcrMs = 75, TotalMs = 110 });
            buffer.Record(new PipelineDiagnosticRecord { Game = "Game", Epoch = 7, Kind = "ocr-options", OcrMs = 40, TotalMs = 90 });
            window.ObserveFrame(350, 5, 60, 70, 50, hasRows: false, pointerHit: false, outside: true, noInk: true);
            window.ObserveFrame(350, 5, 60, 65, 40, hasRows: true, pointerHit: false);
            window.ObserveFrame(350, 5, 60, 65, 30, hasRows: true, pointerHit: true, reused: true);
            var row = window.Finish(start + 10L * Stopwatch.Frequency, TimeSpan.FromSeconds(13), 8);
            Assert.AreEqual("cpu-window", row.Kind);
            Assert.AreEqual("options-on", row.Outcome);
            Assert.AreEqual(10000d, row.TotalMs);
            Assert.AreEqual(10d, row.CpuWindow.ProcessCpuPercent.Value, 0.0001);
            Assert.AreEqual(0.25d, window.ChoiceFrameThreadCpuPercent.Value, 0.0001);
            Assert.AreEqual(0.15d, window.ChoiceLayoutThreadCpuPercent.Value, 0.0001);
            Assert.AreEqual(2, window.MainCaptures);
            Assert.AreEqual(8d, window.MainCaptureMs);
            Assert.AreEqual(3, window.MainOcrCalls);
            Assert.AreEqual(225d, window.MainOcrMs);
            Assert.AreEqual(1, window.ChoiceOcrCalls);
            Assert.AreEqual(40d, window.ChoiceOcrMs);
            Assert.AreEqual(1050d, window.ChoiceCaptureMs);
            Assert.AreEqual(15d, window.ChoiceConversionMs);
            Assert.AreEqual(180d, window.ChoiceLayoutMs);
            Assert.AreEqual(3, window.ChoiceLayouts);
            Assert.AreEqual(1, window.ChoiceNoInkSkips);
            Assert.AreEqual(1, window.ChoiceLayoutReuses);
            Assert.AreEqual(1, window.LayoutsRequestedOutsideArea);
            Assert.AreEqual(1, window.EmptyLayouts);
            Assert.AreEqual(1, window.PointerHits);
        }

        [TestMethod]
        public void CpuWindow_ReportsFailuresAndKeepsZeroCountsForDisabledOptions()
        {
            var window = new PipelineCpuWindow("Game", 1, true, 0, TimeSpan.Zero);
            window.ObserveFrame(7, null, null, null, null, hasRows: null, pointerHit: false);
            window.Finish(10L * Stopwatch.Frequency, TimeSpan.Zero, 8);
            Assert.AreEqual(1, window.ChoiceCaptures);
            Assert.AreEqual(0, window.ChoiceConversions);
            Assert.AreEqual(0, window.ChoiceLayouts);
            Assert.AreEqual(0, window.EmptyLayouts);
            Assert.AreEqual(1, window.ChoiceFrameFailures);
            Assert.AreEqual(1, window.ThreadTimeFailures);
            Assert.IsNull(window.ChoiceFrameThreadCpuPercent);

            var disabled = new PipelineCpuWindow("Game", 1, false, 0, TimeSpan.Zero);
            disabled.ObserveFrame(10, 2, 3, 4, 1, true, false);
            var row = disabled.Finish(10L * Stopwatch.Frequency, TimeSpan.Zero, 8);
            var settings = new JsonSerializerSettings { DefaultValueHandling = DefaultValueHandling.Ignore, NullValueHandling = NullValueHandling.Ignore };
            string json = JsonConvert.SerializeObject(row, settings);
            StringAssert.Contains(json, "options-off");
            StringAssert.Contains(json, "\"ChoiceCaptures\":0");
            StringAssert.Contains(json, "\"ChoiceOcrCalls\":0");
            StringAssert.Contains(json, "\"MainOcrCalls\":0");
            Assert.IsFalse(JsonConvert.SerializeObject(new PipelineDiagnosticRecord(), settings).Contains("CpuWindow"));
        }
    }
}
