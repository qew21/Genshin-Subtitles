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
    }
}
