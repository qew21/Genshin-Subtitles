using System;
using System.Collections.Generic;

namespace GI_Subtitles.Core.Overlay
{
    public sealed class PipelineDiagnosticRecord
    {
        public int SchemaVersion { get; set; } = 1;
        public string CaptureBackend { get; set; }
        public string OcrBackend { get; set; }
        public string OcrModel { get; set; }
        public DateTime Utc { get; set; } = DateTime.UtcNow;
        public string Kind { get; set; }
        public long Id { get; set; }
        public long SampleId { get; set; }
        public string Outcome { get; set; }
        public string Source { get; set; }
        public string Game { get; set; }
        public int Epoch { get; set; }
        public int? Pair { get; set; }
        public double TotalMs { get; set; }
        public double QueueMs { get; set; }
        public double CaptureMs { get; set; }
        public double PrepareMs { get; set; }
        public double HashMs { get; set; }
        public double OcrMs { get; set; }
        public double MatchMs { get; set; }
        public double UiWaitMs { get; set; }
        public double ApplyMs { get; set; }
        public int Captures { get; set; }
        public int CaptureFailures { get; set; }
        public int ReusedRequests { get; set; }
        public long CapturedPixels { get; set; }
        public int SkippedMenu { get; set; }
        public int SkippedOcrBusy { get; set; }
        public int SkippedSamplerBusy { get; set; }
        public int TextLength { get; set; }
        public string LargestMeasuredStage
        {
            get
            {
                string stage = "none";
                double largest = 0;
                Action<string, double> consider = (name, cost) => { if (cost > largest) { largest = cost; stage = name; } };
                consider("capture", CaptureMs); consider("prepare", PrepareMs); consider("hash", HashMs);
                consider("ocr", OcrMs); consider("match", MatchMs); consider("ui-wait", UiWaitMs);
                consider("queue-wait", QueueMs); consider("apply-other", Math.Max(0, ApplyMs - MatchMs));
                return stage;
            }
        }
    }

    /// <summary>UI-thread ring buffer. No text, images or continuous disk writes.</summary>
    public sealed class PipelineDiagnostics
    {
        public const int Capacity = 256;
        private readonly Queue<PipelineDiagnosticRecord> _records = new Queue<PipelineDiagnosticRecord>();
        public Action<PipelineDiagnosticRecord> Observer { get; set; }
        public void Record(PipelineDiagnosticRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (_records.Count == Capacity) _records.Dequeue();
            _records.Enqueue(record);
            Observer?.Invoke(record);
        }
        public PipelineDiagnosticRecord[] Snapshot() => _records.ToArray();
        public PipelineDiagnosticRecord FindSample(long id)
        {
            if (id == 0) return null;
            foreach (var record in _records) if (record.Kind == "sampling" && record.Id == id) return record;
            return null;
        }
    }
}
