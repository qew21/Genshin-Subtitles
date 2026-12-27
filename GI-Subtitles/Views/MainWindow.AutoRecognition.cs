using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using GI_Subtitles.Core.Config;
using GI_Subtitles.Core.Overlay;
using GI_Subtitles.Core.Screen;
using GI_Subtitles.Common;

namespace GI_Subtitles.Views
{
    public partial class MainWindow
    {
        private readonly GameAutoRecognition _autoRecognition = new GameAutoRecognition();
        private readonly DispatcherTimer _gameWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        private bool _gameProbeBusy, _recognitionClosing, _autoRecognitionInitialized;
        private int _recognitionEpoch;
        private volatile Tuple<string, IntPtr> _watchedGame;
        private string _autoStatusKey;

        private void InitializeAutoRecognition()
        {
            _autoRecognitionInitialized = true;
            _gameWatch.Tick += async (_, __) => await WatchSelectedGameAsync();
            _gameWatch.Start();
            _ = WatchSelectedGameAsync();
        }

        private bool AutomaticRecognitionEnabled => Config.Get("AutoRecognizeGame", false);

        private IntPtr? RequiredCaptureWindow(string game)
        {
            if (!AutomaticRecognitionEnabled) return null;
            var watched = _watchedGame;
            return watched != null && string.Equals(watched.Item1, game, StringComparison.Ordinal) ? watched.Item2 : IntPtr.Zero;
        }

        private string RecognitionBlockedReason()
        {
            if (data?.EngineLoadFailed == true) return "AutoRecognition_Engine";
            if (data?.IsLiveMatchDataReady != true) return "AutoRecognition_Data";
            if (!_overlaySession.HasValidCapture) return "AutoRecognition_Region";
            return null;
        }

        private async Task WatchSelectedGameAsync()
        {
            if (_gameProbeBusy || _recognitionClosing) return;
            if (!AutomaticRecognitionEnabled)
            {
                PublishAutoState("AutoRecognition_Disabled");
                return;
            }
            _gameProbeBusy = true;
            string game = _overlaySession.AppliedGame;
            try
            {
                IntPtr handle = IntPtr.Zero;
                GamePresence presence = await Task.Run(() => GameWindowLocator.Probe(game, out handle));
                if (_recognitionClosing || !AutomaticRecognitionEnabled || game != _overlaySession.AppliedGame) return;
                var watched = _watchedGame;
                if (watched?.Item1 != game || (watched.Item2 != IntPtr.Zero && handle != watched.Item2))
                    SetRecognitionRunning(false);
                if (watched?.Item1 != game || watched.Item2 != handle)
                    _watchedGame = Tuple.Create(game, handle);
                if (presence == GamePresence.Foreground && !GameWindowLocator.IsForegroundGameWindow(handle))
                    presence = GamePresence.Background;
                string blocked = RecognitionBlockedReason();
                AutoRecognitionState state = _autoRecognition.Evaluate(true, presence, blocked == null, false);
                SetRecognitionRunning(state == AutoRecognitionState.Running);
                PublishAutoState(state == AutoRecognitionState.NotReady ? blocked : "AutoRecognition_" + state);
            }
            catch (Exception ex)
            {
                if (!_recognitionClosing && AutomaticRecognitionEnabled)
                {
                    SetRecognitionRunning(false);
                    if (_autoStatusKey != "AutoRecognition_DetectionFailed")
                        Logger.Log.Error("Automatic game detection failed; check the game profile and retry.", ex);
                    _autoRecognition.Evaluate(true, GamePresence.Closed, false, true);
                    PublishAutoState("AutoRecognition_DetectionFailed");
                }
            }
            finally { _gameProbeBusy = false; }
        }

        private void PublishAutoState(string key)
        {
            data?.SetAutoRecognitionStatus(key);
            if (_autoStatusKey == key) return;
            _autoStatusKey = key;
            Logger.Log.Info("Automatic recognition: " + key);
            _overlaySession.NoteAutoRecognitionState(key);
        }

        internal void AutoRecognitionSettingChanged()
        {
            if (!_autoRecognitionInitialized) return;
            // Changing this option explicitly rearms automatic recognition.
            _autoRecognition.SetUserPaused(false);
            if (AutomaticRecognitionEnabled) SetRecognitionRunning(false);
            _ = WatchSelectedGameAsync();
        }

        private void ToggleRecognitionByUser()
        {
            if (AutomaticRecognitionEnabled)
            {
                bool pause = !_autoRecognition.UserPaused;
                _autoRecognition.SetUserPaused(pause);
                if (pause)
                {
                    SetRecognitionRunning(false);
                    PublishAutoState("AutoRecognition_UserPaused");
                }
                else _ = WatchSelectedGameAsync();
                return;
            }
            SetRecognitionRunning(!OCRTimer.IsEnabled);
            if (OCRTimer.IsEnabled) System.Media.SystemSounds.Exclamation.Play();
            else System.Media.SystemSounds.Hand.Play();
        }

        private void SetRecognitionRunning(bool running)
        {
            if (running && _recognitionClosing) return;
            if (_overlaySession.RecognitionRunning == running) return;
            if (!running)
            {
                ++_recognitionEpoch;
                OCRTimer.Stop();
                UITimer.Stop();
                StopDialoguePointer();
                if (_dragHandleDragging) FinishDragHandle(commit: false);
                _overlaySession.StopRecognition(clearDisplay: AutomaticRecognitionEnabled);
                if (!_isOcrRunning && !_autoRegionOcrInFlight)
                    _overlaySession.CompleteOcr(miss: true);
                _forceRefreshPending = false;
                StopAudio();
                DisposePairBuffers();
                ResetExtraPathSamplingState();
#if BORDERLESS_CAPTURE_PREVIEW
                _borderlessCapture.RequestReset();
#else
                _dwmCapture.RequestReset();
#endif
                SwitchIcon("mask.ico");
            }
            else
            {
                _overlaySession.StartRecognition();
                UpdateOcrSamplingInterval();
                OCRTimer.Start();
                UITimer.Start();
                UpdateDialoguePointerTimer();
                SwitchIcon("running.ico");
            }
            UpdateDebugSamplingOverlayVisibility();
            ApplyPairOverlay();
            if (running) RaiseOverlay("start");
            UpdateDragHandle();
        }

        private bool AllowAutomaticCapture()
        {
            if (_recognitionClosing) return false;
            if (!AutomaticRecognitionEnabled) return true;
            if (_overlaySession.RecognitionRunning &&
                GameWindowLocator.IsForegroundGameWindow(RequiredCaptureWindow(_overlaySession.AppliedGame) ?? IntPtr.Zero))
                return true;
            SetRecognitionRunning(false);
            return false;
        }
    }
}
