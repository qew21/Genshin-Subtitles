using System;
using System.IO;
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
                _pipelineLog.TryRecord(record, record.Kind == "sampling" ? null : _pipelineDiagnostics.FindSample(record.SampleId));
            };
        }
    }
}
