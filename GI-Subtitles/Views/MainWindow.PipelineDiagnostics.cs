using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using GI_Subtitles.Core.Overlay;
using GI_Subtitles.Common;

namespace GI_Subtitles.Views
{
    public partial class MainWindow
    {
        private readonly PipelineDiagnostics _pipelineDiagnostics = new PipelineDiagnostics();
        private PipelineDiagnosticLog _pipelineLog;
        private object _diagnosticEngine;
        private string _diagnosticModel, _diagnosticBackend;
        private PipelineCpuWindow _cpuWindow;
        private bool? _sessionCpuDiagnostics;

        // Allow a live A/B comparison without enabling verbose dispatcher
        // tracing, restarting the game or writing a persistent setting.
        internal bool CpuDiagnosticsEnabled
        {
            get => _sessionCpuDiagnostics ?? debug;
            set
            {
                _sessionCpuDiagnostics = value;
                _cpuWindow = null;
                if (value && _overlaySession.RecognitionRunning) UpdateCpuDiagnostics();
            }
        }

        private void InitializePipelineDiagnostics()
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GI-Subtitles", "Diagnostics");
            _pipelineLog = new PipelineDiagnosticLog(directory, message => Logger.Log.Warn(message));
            _pipelineDiagnostics.Observer = record =>
            {
                if (!ReferenceEquals(_diagnosticEngine, data?.engine))
                {
                    _diagnosticEngine = data?.engine;
                    _diagnosticModel = data?.engine?.ModelVersionName;
                    _diagnosticBackend = data?.engine?.ActiveExecutionProvider.ToString();
                }
#if BORDERLESS_CAPTURE_PREVIEW
                record.CaptureBackend = "windows-graphics-capture-preview";
#else
                record.CaptureBackend = _useLegacyScreenCapture ? "gdi-desktop" : "dwm-shared-surface";
#endif
                record.OcrModel = _diagnosticModel;
                record.OcrBackend = _diagnosticBackend;
                _cpuWindow?.Observe(record);
                _pipelineLog.TryRecord(record, record.Kind == "sampling" ? null : _pipelineDiagnostics.FindSample(record.SampleId));
            };
        }

        // Reuse the recognition UI tick. Restart the baseline on pause/resume, game
        // change or option toggle instead of mixing distinct workloads in one row.
        private void UpdateCpuDiagnostics()
        {
            string game = _overlaySession.AppliedGame;
            bool options = _overlaySession.AllowsDialogueOptionScan;
            long now = Stopwatch.GetTimestamp();
            bool same = _cpuWindow?.Matches(game, _recognitionEpoch, options) == true;
            if (same && !_cpuWindow.Due(now)) return;
            try
            {
                using var process = Process.GetCurrentProcess();
                TimeSpan cpu = process.TotalProcessorTime;
                if (same) _pipelineDiagnostics.Record(_cpuWindow.Finish(now, cpu, Environment.ProcessorCount));
                _cpuWindow = new PipelineCpuWindow(game, _recognitionEpoch, options, now, cpu);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                _cpuWindow = null;
                Logger.Log.Warn("Cannot measure subtitle process CPU: " + ex.Message);
            }
        }

        // All three stages run synchronously on one worker. Thread CPU is a subset
        // of process CPU: it excludes other OpenCV workers and time waiting for capture.
        private sealed class ChoiceFrameTiming
        {
            [DllImport("kernel32.dll")]
            private static extern IntPtr GetCurrentThread();

            [DllImport("kernel32.dll")]
            private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit,
                out long kernel, out long user);

            private static long? CpuTicks() =>
                GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user)
                    ? kernel + user : (long?)null;

            private readonly long? _cpu = CpuTicks();
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private long? _layoutCpu, _endCpu;
            private double? _capture, _converted;
            private double _end;
            internal void Captured() => _capture = _clock.Elapsed.TotalMilliseconds;
            internal void Converted()
            {
                _converted = _clock.Elapsed.TotalMilliseconds;
                _layoutCpu = CpuTicks();
            }
            internal void Finish()
            {
                _end = _clock.Elapsed.TotalMilliseconds;
                _endCpu = CpuTicks();
            }

            internal void Report(PipelineCpuWindow window, bool? hasRows, bool hit, bool outside, bool noInk, bool reused) =>
                window.ObserveFrame(_capture ?? _end, (_converted ?? _end) - _capture, _end - _converted,
                    (_endCpu - _cpu) / (double)TimeSpan.TicksPerMillisecond,
                    (_endCpu - _layoutCpu) / (double)TimeSpan.TicksPerMillisecond, hasRows, hit, outside, noInk, reused);
        }
    }
}
