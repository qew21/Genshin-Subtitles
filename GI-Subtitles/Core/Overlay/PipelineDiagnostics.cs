using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json;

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
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        internal PipelineCpuWindow CpuWindow { get; set; }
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

    /// <summary>
    /// UI-thread totals before per-outcome log throttling. Stage times are elapsed time;
    /// only the CPU counters exclude waits. A finished window is handed off to the log
    /// and never reused, so the background serializer cannot race the next interval.
    /// </summary>
    internal sealed class PipelineCpuWindow
    {
        private readonly string _game;
        private readonly int _epoch;
        private readonly bool _options;
        private readonly long _start;
        private readonly TimeSpan _startCpu;
        private double _frameCpuMs, _layoutCpuMs;

        internal PipelineCpuWindow(string game, int epoch, bool options, long start, TimeSpan startCpu)
        {
            _game = game;
            _epoch = epoch;
            _options = options;
            _start = start;
            _startCpu = startCpu;
        }

        internal bool Matches(string game, int epoch, bool options) =>
            _game == game && _epoch == epoch && _options == options;
        internal bool Due(long now) => now - _start >= 10L * Stopwatch.Frequency;

        public int LogicalProcessors { get; private set; }
        public double? ProcessCpuPercent { get; private set; }
        public double? ChoiceFrameThreadCpuPercent { get; private set; }
        public double? ChoiceLayoutThreadCpuPercent { get; private set; }
        public int ThreadTimeFailures { get; private set; }
        public int MainCaptures { get; private set; }
        public double MainCaptureMs { get; private set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public int MainOcrCalls { get; private set; }
        public double MainOcrMs { get; private set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public int ChoiceOcrCalls { get; private set; }
        public double ChoiceOcrMs { get; private set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public int ChoiceCaptures { get; private set; }
        public double ChoiceCaptureMs { get; private set; }
        public int ChoiceConversions { get; private set; }
        public double ChoiceConversionMs { get; private set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public int ChoiceLayouts { get; private set; }
        // Subsets of ChoiceLayouts. Its time still includes the precheck and comparison.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public int ChoiceNoInkSkips { get; private set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public int ChoiceLayoutReuses { get; private set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public int LayoutsRequestedOutsideArea { get; private set; }
        public double ChoiceLayoutMs { get; private set; }
        public int ChoiceFrameFailures { get; private set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public int EmptyLayouts { get; private set; }
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
        public int PointerHits { get; private set; }

        internal void Observe(PipelineDiagnosticRecord record)
        {
            if (record.Game != _game || record.Epoch != _epoch) return;
            switch (record.Kind)
            {
                case "sampling":
                    MainCaptures += record.Captures;
                    MainCaptureMs += record.CaptureMs;
                    break;
                case "ocr" when record.OcrMs > 0: // Exclude image cache hits.
                    MainOcrCalls++;
                    MainOcrMs += record.OcrMs;
                    break;
                case "ocr-options" when _options && record.OcrMs > 0:
                    ChoiceOcrCalls++;
                    ChoiceOcrMs += record.OcrMs;
                    break;
            }
        }

        internal void ObserveFrame(double captureMs, double? conversionMs, double? layoutMs,
            double? threadCpuMs, double? layoutThreadCpuMs, bool? hasRows, bool pointerHit, bool outside = false,
            bool noInk = false, bool reused = false)
        {
            if (!_options) return;
            ChoiceCaptures++;
            ChoiceCaptureMs += captureMs;
            if (conversionMs.HasValue) { ChoiceConversions++; ChoiceConversionMs += conversionMs.Value; }
            if (layoutMs.HasValue)
            {
                ChoiceLayouts++;
                if (reused) ChoiceLayoutReuses++;
                else if (noInk) ChoiceNoInkSkips++;
                ChoiceLayoutMs += layoutMs.Value;
                if (outside) LayoutsRequestedOutsideArea++;
            }
            if (hasRows == null) ChoiceFrameFailures++;
            else if (!hasRows.Value) EmptyLayouts++;
            else if (pointerHit) PointerHits++;
            if (!threadCpuMs.HasValue || (layoutMs.HasValue && !layoutThreadCpuMs.HasValue))
                ThreadTimeFailures++;
            else
            {
                _frameCpuMs += threadCpuMs.Value;
                _layoutCpuMs += layoutThreadCpuMs.GetValueOrDefault();
            }
        }

        internal PipelineDiagnosticRecord Finish(long now, TimeSpan cpu, int logicalProcessors)
        {
            double durationMs = (now - _start) * 1000d / Stopwatch.Frequency;
            double percentPerMs = 100d / durationMs / logicalProcessors;
            LogicalProcessors = logicalProcessors;
            ProcessCpuPercent = (cpu - _startCpu).TotalMilliseconds * percentPerMs;
            if (ThreadTimeFailures == 0 && ChoiceCaptures != 0)
            {
                ChoiceFrameThreadCpuPercent = _frameCpuMs * percentPerMs;
                ChoiceLayoutThreadCpuPercent = _layoutCpuMs * percentPerMs;
            }
            return new PipelineDiagnosticRecord
            {
                Kind = "cpu-window", Game = _game, Epoch = _epoch, TotalMs = durationMs,
                Outcome = _options ? "options-on" : "options-off", CpuWindow = this
            };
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
