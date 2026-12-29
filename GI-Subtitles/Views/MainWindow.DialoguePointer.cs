using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using GI_Subtitles.Core.Config;
using GI_Subtitles.Core.Input;
using GI_Subtitles.Core.Overlay;
using GI_Subtitles.Core.Screen;
using GI_Subtitles.Services.OCR;
using GI_Subtitles.Services.Translation;
using OpenCvSharp;
using OpenCvSharp.Extensions;
using PaddleOCRSharp;
using Pixel = OpenCvSharp.Point;
using ScreenPoint = System.Drawing.Point;
using Choice = GI_Subtitles.Services.OCR.DialogueChoiceTracker.Target;

namespace GI_Subtitles.Views
{
    public partial class MainWindow
    {
        private readonly DispatcherTimer _choiceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        private readonly DialoguePointerInput _choiceInput = new DialoguePointerInput();
        private readonly DialogueChoiceTracker _choices = new DialogueChoiceTracker();
        private GameWindowInfo _choiceWindow;
        private DialogueChoiceArea _choiceArea;
        private OptimizedMatcher _choiceMatcher;
        private string _choiceGame;
        private IntPtr _lastForeground;
        private int _nextWindowLookup, _choiceEpoch, _lastChoiceCapture, _nextInputRetry;
        private bool _choiceCaptureBusy, _captureImmediately;
        private Choice _requestedChoice;
        private volatile string _choiceScanState = "not-armed";
        private DateTime _nextChoiceError;
        private DateTime _retryCaptureAt;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetCursorPos(out ScreenPoint point);

        private bool DialogueEnabled => !_recognitionClosing && _overlaySession.RecognitionRunning &&
            _overlaySession.AllowsDialogueOptionScan && _overlaySession.HasValidCapture &&
            data?.engine != null && data.IsLiveMatchDataReady;

        private void UpdateDialoguePointerTimer()
        {
            if (CpuDiagnosticsEnabled) UpdateCpuDiagnostics();
            if (DialogueEnabled)
            {
                if (!_choiceTimer.IsEnabled) _choiceTimer.Start();
            }
            else if (_choiceTimer.IsEnabled) StopDialoguePointer();
        }

        private void StopDialoguePointer()
        {
            _choiceTimer.Stop();
            ResetDialogueOptions();
        }

        internal void ResetDialogueOptions()
        {
            _choiceEpoch++;
            _choiceInput.Stop();
            _choiceWindow = null;
            _choiceArea = default;
            _choiceMatcher = null;
            _choiceGame = null;
            _choices.Patterns = null;
            _lastForeground = IntPtr.Zero;
            _choices.Dispose();
            _requestedChoice = null;
            _choiceScanState = "not-armed";
            _overlaySession.CancelDialogueButton();
            if (!_recognitionClosing && IsLoaded) ApplyDialogueChoiceEchoOverlay();
        }

        internal void ForgetDialogueLearning(string game)
        {
            DialogueChoicePatterns.Forget(new AppConfigMap(), game);
        }

        private bool DialogueInForeground =>
            DialogueEnabled && _overlaySession.IsClickThrough && notify?.isContextMenuOpen != true &&
            _choiceGame == _overlaySession.AppliedGame && _choiceMatcher == data.Matcher &&
            _choiceWindow != null && GameWindowLocator.IsForegroundGameWindow(_choiceWindow.Handle);

        // Bind to the actual foreground game, even for legacy desktop capture.
        // Never collect pointer events while another application has focus.
        private bool BindChoiceWindow(int now)
        {
            string game = _overlaySession.AppliedGame;
            IntPtr foreground = GetForegroundWindow();
            if (!_overlaySession.IsClickThrough || notify?.isContextMenuOpen == true ||
                foreground == IntPtr.Zero || (RequiredCaptureWindow(game) is IntPtr required && required != foreground))
            {
                if (_choiceWindow != null) ResetDialogueOptions();
                return false;
            }
            if (_choiceWindow != null && (_choiceGame != game || foreground != _choiceWindow.Handle || _choiceMatcher != data?.Matcher))
                ResetDialogueOptions();
            GameWindowInfo window;
            if (_lastForeground != foreground || unchecked(now - _nextWindowLookup) >= 0)
            {
                _lastForeground = foreground;
                _nextWindowLookup = unchecked(now + 1500);
                if (!GameWindowLocator.TryFind(game, out window, true, foreground))
                {
                    if (_choiceWindow != null) ResetDialogueOptions();
                    _choiceScanState = "game-not-foreground";
                    return false;
                }
            }
            else if (_choiceWindow == null) return false;
            else if (!GameWindowLocator.TryRefresh(_choiceWindow, out window))
            {
                ResetDialogueOptions();
                return false;
            }
            if (_choiceWindow != null && _choiceWindow.ClientBounds != window.ClientBounds)
                ResetDialogueOptions();
            if (_choiceWindow == null)
            {
                _choiceGame = game;
                _choiceArea = new DialogueChoiceArea(window.ClientBounds);
                _choices.Patterns = new DialogueChoicePatterns(new AppConfigMap(), game, _choiceArea);
            }
            if (_choiceWindow == null || (!_choiceInput.IsActive && unchecked(now - _nextInputRetry) >= 0))
            {
                _captureImmediately = true;
                if (!_choiceInput.Start(new WindowInteropHelper(this).Handle))
                    _nextInputRetry = unchecked(now + 15000);
                Logger.Log.Debug($"[DialogueOptions] game={game} client={window.ClientBounds} mouse={_choiceInput.IsActive}");
            }
            _choiceWindow = window;
            _choiceMatcher = data?.Matcher;
            return true;
        }

        private void ReadDialogueInput(int msg, IntPtr lParam)
        {
            try
            {
                if (!_choiceInput.TryRead(msg, lParam, out var position, out bool down, out bool up, out int time) ||
                    !DialogueInForeground || unchecked(Environment.TickCount - time) > DialogueChoiceTracker.FrameLifetimeMs) return;
                var area = _choiceArea;
                Pixel pointer = area.Pointer(position, _overlaySession.Pairs);
                if (down && _choices.Press(pointer, time))
                {
                    _captureImmediately = true;
                    // Schedule an immediate capture on the WPF dispatcher, without
                    // waiting for the next timer tick or taking over WM_INPUT.
                    int epoch = _choiceEpoch;
                    Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                    {
                        if (epoch == _choiceEpoch && _captureImmediately && !_choiceCaptureBusy && DialogueInForeground)
                            CaptureDialoguePointer(area, pointer);
                    }));
                }
                if (up) _choices.Release(pointer, time);
            }
            catch (Exception ex) { DialogueFailure(ex); }
        }

        private void DialogueFailure(Exception error)
        {
            ResetDialogueOptions();
            _choiceScanState = "capture-or-input-error";
            _retryCaptureAt = DateTime.UtcNow.AddMilliseconds(800);
            if (DateTime.UtcNow < _nextChoiceError) return;
            _nextChoiceError = DateTime.UtcNow.AddSeconds(10);
            Logger.Log.Warn($"[DialogueOptions] Capture or input failed: {error}");
        }

        private void DialoguePointerTick(object sender, EventArgs args)
        {
            try
            {
                if (!DialogueEnabled) { StopDialoguePointer(); return; }
                if (DateTime.UtcNow < _retryCaptureAt) return;
                int now = Environment.TickCount;
                if (!BindChoiceWindow(now)) return;
                if (!GetCursorPos(out var position))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                var area = _choiceArea;
                Pixel pointer = area.Pointer(position, _overlaySession.Pairs);
                UpdateDialogueChoice(pointer, now);

                // Pre-click history must remain available even when the main OCR engine
                // is busy. Never queue captures behind an outstanding capture.
                bool familiar = pointer.X >= 0 && _choices.Patterns.Contains(
                    new OpenCvSharp.Size(area.Client.Width, area.Client.Height),
                    new Pixel(position.X - area.Client.Left, position.Y - area.Client.Top));
                int interval = _choices.CaptureInterval(pointer, familiar);
                if (_choiceCaptureBusy || (!_captureImmediately && unchecked(now - _lastChoiceCapture) < interval)) return;
                CaptureDialoguePointer(area, pointer);
            }
            catch (Exception ex) { DialogueFailure(ex); }
        }

        private async void CaptureDialoguePointer(DialogueChoiceArea area, Pixel requestedAt)
        {
            _captureImmediately = false;
            _lastChoiceCapture = Environment.TickCount;
            _choiceCaptureBusy = true;
            int epoch = _choiceEpoch;
            int recognitionEpoch = _recognitionEpoch;
            var handle = _choiceWindow.Handle;
            string game = _choiceGame;
            Mat frame = null;
            DialogueButtonLocator.Layout layout = null;
            ChoiceFrameTiming timing = null;
            bool measure = CpuDiagnosticsEnabled;
            bool pointerHit = false;
            try
            {
                int captureStarted = 0, captureFinished = 0;
                frame = await Task.Run(() =>
                {
                    if (!GameWindowLocator.IsForegroundGameWindow(handle)) return null;
                    if (measure) timing = new ChoiceFrameTiming();
                    Mat pixels = null;
                    try
                    {
                        // The shared capture backend may wait for a subtitle read.
                        // Bound the pixel acquisition separately from layout analysis.
                        captureStarted = Environment.TickCount;
                        using var bitmap = CaptureRectangleScaled(area.Capture, area.MaxSide, game, handle);
                        captureFinished = Environment.TickCount;
                        timing?.Captured();
                        pixels = bitmap.ToMat();
                        timing?.Converted();
                        layout = area.Detect(pixels);
                        timing?.Finish();
                        return pixels;
                    }
                    catch
                    {
                        timing?.Finish();
                        pixels?.Dispose();
                        throw;
                    }
                });
                if (frame == null || epoch != _choiceEpoch || !DialogueInForeground || area.Client != _choiceWindow.ClientBounds) return;
                if (!GetCursorPos(out var position))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                var pointer = area.Pointer(position, _overlaySession.Pairs);
                if (timing != null) pointerHit = layout.HitTest(pointer) != null;
                var owned = frame;
                frame = null;
                _choices.Observe(owned, captureStarted, pointer, layout, captureFinished);
                UpdateDialogueChoice(pointer, Environment.TickCount);
            }
            catch (Exception ex)
            {
                if (epoch == _choiceEpoch) DialogueFailure(ex);
            }
            finally
            {
                frame?.Dispose();
                _choiceCaptureBusy = false;
                if (timing != null && _cpuWindow?.Matches(game, recognitionEpoch, true) == true)
                    timing.Report(_cpuWindow, layout?.HasRows, pointerHit, requestedAt.X < 0 || requestedAt.Y < 0,
                        layout == DialogueButtonLocator.Layout.NoInk, layout != null && area.LayoutReused);
            }
        }

        private void UpdateDialogueChoice(Pixel pointer, int now)
        {
            Choice target = _choices.Current(pointer, now);
            _choiceScanState = _choices.Confirmed ? "confirmed" : _choices.TrackingClick ? "click" :
                target != null ? "hover" : _choices.OverButton ? "dwell" : "no-button";
            if (!_choiceInput.IsActive) _choiceScanState = "preview-only-input-unavailable";
            if (_requestedChoice != null && _requestedChoice != target)
            {
                _requestedChoice = null;
                _overlaySession.CancelDialogueButton();
                ApplyDialogueChoiceEchoOverlay();
            }
            if (_choices.Confirmed && target?.Readable == true)
            {
                _choices.LearnConfirmed();
                if (target.Translation == null)
                {
                    _choices.Dispose();
                    if (_overlaySession.SetDialogueHoverPreview(null)) ApplyDialogueChoiceEchoOverlay();
                    return;
                }
            }
            if (_choices.Confirmed && target?.Translation != null)
            {
                string content = target.Translation;
                string key = target.VoiceKey;
                bool voice = _choices.CanPlayConfirmedVoice &&
                    !string.IsNullOrWhiteSpace(key) && Config.Get("PlayVoice", false);
                Logger.Log.Debug($"[DialogueOptions] game={_choiceGame} confirmed voice={voice}");
                _choices.Dispose();
                if (_overlaySession.ConfirmDialogueButton(content, voice, original: key))
                    MaybePlayPairVoice(key, confirmedChoice: true);
                ApplyPairOverlay();
                return;
            }

            if (_overlaySession.SetDialogueHoverPreview(target?.Translation, target?.VoiceKey)) ApplyDialogueChoiceEchoOverlay();
            if (target == null || target.Translation != null || target.Readable || _requestedChoice != null ||
                data?.engine == null || data.Matcher == null) return;
            if (target.Attempts > 0 && unchecked(now - target.RetryAt) < 0) return;
            _requestedChoice = target;
            _overlaySession.QueueDialogueButtonOcr();
            ContinueOcrPipeline();
        }

        private void TryStartDialogueOptionsOcr()
        {
            if (_requestedChoice == null || !DialogueInForeground ||
                !_overlaySession.IsOcrWorkCurrent(_overlaySession.BusyOcrSlot, _overlaySession.BusyOcrGeneration))
            {
                _overlaySession.CompleteOcr(miss: true);
                TryStartBusyOcr();
                return;
            }
            _ = RecognizeDialogueButtonAsync(_requestedChoice);
        }

        internal static string ReadButtonLines(OCRResult result)
        {
            if (result?.TextBlocks == null) throw new InvalidOperationException("Dialogue OCR returned no text block collection.");
            // One button can wrap. The first line is part of the choice, never a speaker name.
            var blocks = result.TextBlocks
                .Where(b => b.Score >= 0.45f && !string.IsNullOrWhiteSpace(b.Text))
                .Select(b => new
                {
                    Left = b.BoxPoints.Min(p => p.X),
                    Top = b.BoxPoints.Min(p => p.Y),
                    Bottom = b.BoxPoints.Max(p => p.Y),
                    Text = b.Text.Trim()
                }).OrderBy(b => b.Top).ToArray();
            var lines = new System.Collections.Generic.List<string>();
            for (int start = 0; start < blocks.Length;)
            {
                // Baselines of fragments on the same row can differ by a few pixels.
                float middle = (blocks[start].Top + blocks[start].Bottom) / 2;
                int end = start + 1;
                while (end < blocks.Length && blocks[end].Top <= middle) end++;
                lines.Add(string.Join(" ", blocks.Skip(start).Take(end - start).OrderBy(b => b.Left).Select(b => b.Text)));
                start = end;
            }
            return string.Join(" ", lines);
        }

        private async Task RecognizeDialogueButtonAsync(Choice target)
        {
            int epoch = _choiceEpoch;
            int recognitionEpoch = _recognitionEpoch;
            int? generation = _overlaySession.BusyOcrGeneration;
            string game = _choiceGame;
            var engine = data.engine;
            var matcher = data.Matcher;
            long id = Interlocked.Increment(ref _ocrDiagnosticSequence);
            var timer = Stopwatch.StartNew();
            double ocrMs = 0;
            bool measure = CpuDiagnosticsEnabled;
            bool current = false;
            string text = null;
            _isOcrRunning = true;
            try
            {
                using var image = target.CopyForOcr();
                var result = await Task.Run(() =>
                {
                    long start = measure ? Stopwatch.GetTimestamp() : 0;
                    OCRResult ocr;
                    try { ocr = engine.DetectTextFromMat(image); }
                    finally
                    {
                        if (measure) ocrMs = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
                    }
                    string line = ReadButtonLines(ocr);
                    bool readable = ocr.TextBlocks.Where(b => b.Score >= 0.85f && b.Text != null)
                        .Sum(b => b.Text.Count(char.IsLetterOrDigit)) >= 3;
                    string translation = matcher.FindChoiceMatch(line, out string key);
                    return (line, translation, key, readable);
                });
                current = epoch == _choiceEpoch && _requestedChoice == target && DialogueInForeground &&
                    matcher == data.Matcher && _overlaySession.IsOcrWorkCurrent(LiveOverlaySession.DialogueOptionsOcrSlot, generation);
                if (!current) return;
                text = result.line;
                target.Readable = result.readable;
                if (!string.IsNullOrWhiteSpace(result.translation))
                {
                    target.Translation = result.translation.Trim();
                    target.VoiceKey = result.key;
                }
                Logger.Log.Debug($"[DialogueOptions] game={game} characters={text.Length} matched={target.Translation != null}");
            }
            catch (Exception ex) { Logger.Log.Warn($"[DialogueOptions] OCR or translation failed: {ex}"); }
            finally
            {
                _isOcrRunning = false;
                bool miss = string.IsNullOrWhiteSpace(text);
                bool matchMiss = !miss && target.Translation == null;
                if (_requestedChoice == target)
                {
                    _requestedChoice = null;
                    if (target.Translation == null && !target.Readable)
                    {
                        target.Attempts++;
                        target.RetryAt = unchecked(Environment.TickCount + (400 << Math.Min(3, target.Attempts - 1)));
                        if (_choices.Confirmed && target.Attempts >= 2) _choices.Dispose();
                    }
                }
                if (_overlaySession.BusyOcrSlot == LiveOverlaySession.DialogueOptionsOcrSlot &&
                    _overlaySession.BusyOcrGeneration == generation)
                    _overlaySession.CompleteOcr(miss, content: target.Translation, ocrText: text,
                        original: target.VoiceKey, matchMiss: matchMiss);
                _pipelineDiagnostics.Record(new PipelineDiagnosticRecord
                {
                    Kind = "ocr-options", Id = id, Game = game, Epoch = recognitionEpoch, Source = "dialogue-options",
                    TotalMs = timer.Elapsed.TotalMilliseconds, OcrMs = ocrMs, TextLength = text?.Length ?? 0,
                    Outcome = !current ? "discarded-or-failed" : miss ? "no-options" : matchMiss ? "match-miss" : "options-recognized"
                });
                if (!_recognitionClosing) _ = Dispatcher.BeginInvoke(new Action(ContinueOcrPipeline));
            }
        }
    }
}
