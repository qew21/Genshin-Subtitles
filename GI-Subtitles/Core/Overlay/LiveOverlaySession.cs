using System;
using System.Collections.Generic;
using System.Globalization;
using GI_Subtitles.Core.Cache;

namespace GI_Subtitles.Core.Overlay
{
    public sealed partial class LiveOverlaySession
    {
        public const int DefaultOcrIntervalMs = 400;
        public const int UiMinOcrIntervalMs = 200;
        public const int UiMaxOcrIntervalMs = 1000;
        public const int EngineFloorOcrIntervalMs = 1;
        public const string OcrIntervalConfigKey = "OCRInterval";
        public const int PreviewDurationMs = 10000;
        public const int DialogueChoiceEchoDurationMs = 3000;
        public const int DarkScreenScanIntervalMs = 500;
        public const int DialogueOptionScanIntervalMs = 400;
        public const int DarkScreenOcrSlot = -2;
        public const int DialogueOptionsOcrSlot = -1;
        public const int AutoRegionOcrSlot = -3;
        public const int SettingsPairCap = 4;
        public const int EnginePairCap = SettingsPairCap;
        public const int DefaultSubtitleIdleTimeoutSeconds = 0;
        public const int MinSubtitleIdleTimeoutSeconds = 0;
        public const int MaxSubtitleIdleTimeoutSeconds = 60;
        public const string SubtitleIdleTimeoutConfigKey = "SubtitleIdleTimeout";
        private const string DialogueChoiceEchoPrefix = "◆ ";

        private readonly IOcrIntervalStore _store;
        private readonly ISubtitleIdleTimeoutStore _idleTimeoutStore;
        private readonly IRegionPairStore _pairStore;
        private readonly Func<DateTime> _utcNow;
        private readonly List<RegionPair> _pairs = new List<RegionPair>();
        private readonly List<string> _headers = new List<string>();
        private readonly List<string> _contents = new List<string>();
        private readonly List<int> _recognitionOrders = new List<int>();
        // A transient OCR miss changes the log result but leaves the previous subtitle on screen.
        private readonly List<PairRecognitionResult> _lastResults = new List<PairRecognitionResult>();
        private readonly List<PairRecognitionResult> _displayedResults = new List<PairRecognitionResult>();
        private readonly List<DateTime?> _pairLastAppliedAt = new List<DateTime?>();
        private readonly List<int> _pairGenerations = new List<int>();
        private readonly List<int> _ocrQueue = new List<int>();
        private readonly List<RegionOutline> _previewOutlines = new List<RegionOutline>();
        private readonly List<RegionOutline> _adjustOutlines = new List<RegionOutline>();
        private int _storedMs;
        private int _subtitleIdleTimeoutSeconds = DefaultSubtitleIdleTimeoutSeconds;
        private DateTime? _previewExpiresAt;
        private DateTime? _echoExpiresAt;
        private OverlayRect _darkScreenBand = OverlayRect.Invalid;
        private OverlayRect _darkScreenDisplay = OverlayRect.Invalid;
        private OverlayRect _dialogueOptionDisplay = OverlayRect.Invalid;
        private bool _darkScreenScanOn = true;
        private bool _dialogueOptionScanOn;
        private string _darkScreenHeader = string.Empty;
        private string _darkScreenContent = string.Empty;
        private int _darkScreenRecognitionOrder;
        private DateTime? _darkScreenLastAppliedAt;
        private bool _darkScreenActive;
        private bool _dialogueOptionsActive;
        private bool _dialoguePointerQueued;
        private PairRecognitionResult _lastDarkScreenResult;
        private PairRecognitionResult _lastDialogueOptionsResult;
        private string _echoContent = string.Empty;
        private int _echoRecognitionOrder;
        private string _dialogueHoverContent = string.Empty;
        private string _dialogueHoverOriginal;
        private int _dialogueHoverOrder;
        private DateTime _lastOcrTime = DateTime.MinValue;
        private int? _busyPairIndex;
        private int _recognitionSequence;
        private int _nextPairId = 1;
        private int _darkScreenGeneration;
        private int _dialogueOptionsGeneration;
        private int _autoRegionGeneration;
        private int _busyOcrGeneration;
        private OverlayRect _addCapture = OverlayRect.Invalid;
        private OverlayRect _addDisplay = OverlayRect.Invalid;
        private VoicePlayRequest _pendingVoicePlay;
        private string _appliedGame;
        // Different lines can have the same translation. Keep the source, voice
        // key and translated text together so a cache hit cannot swap the key.
        private readonly LRUCache<string, (string Header, string Content, string Key, string Original)> _matchCache =
            new LRUCache<string, (string, string, string, string)>(100);

        public LiveOverlaySession(IOcrIntervalStore store)
            : this(store, null, null, null, null)
        {
        }

        public LiveOverlaySession(IOcrIntervalStore store, ISubtitleIdleTimeoutStore idleTimeoutStore)
            : this(store, null, null, null, idleTimeoutStore)
        {
        }

        public LiveOverlaySession(IOcrIntervalStore store, Func<DateTime> utcNow)
            : this(store, null, utcNow, null, null)
        {
        }

        public LiveOverlaySession(IOcrIntervalStore store, IRegionPairStore pairStore)
            : this(store, pairStore, null, null, null)
        {
        }

        public LiveOverlaySession(IOcrIntervalStore store, IRegionPairStore pairStore, Func<DateTime> utcNow)
            : this(store, pairStore, utcNow, null, null)
        {
        }

        public LiveOverlaySession(
            IOcrIntervalStore store,
            IRegionPairStore pairStore,
            Func<DateTime> utcNow,
            string appliedGame)
            : this(store, pairStore, utcNow, appliedGame, null)
        {
        }

        public LiveOverlaySession(
            IOcrIntervalStore store,
            IRegionPairStore pairStore,
            Func<DateTime> utcNow,
            string appliedGame,
            ISubtitleIdleTimeoutStore idleTimeoutStore)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _idleTimeoutStore = idleTimeoutStore;
            _pairStore = pairStore;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _appliedGame = OverlayLayoutPersistence.NormalizeGame(appliedGame);
            _storedMs = _store.Read(DefaultOcrIntervalMs);
            _subtitleIdleTimeoutSeconds = ClampSubtitleIdleTimeoutSeconds(
                _idleTimeoutStore != null
                    ? _idleTimeoutStore.Read(DefaultSubtitleIdleTimeoutSeconds)
                    : DefaultSubtitleIdleTimeoutSeconds);
            SubtitlesVisible = true;
            LoadPairs();
        }

        public IReadOnlyList<RegionPair> Pairs
        {
            get { return _pairs; }
        }

        public IReadOnlyList<int> OcrQueue
        {
            get { return _ocrQueue; }
        }

        public int? BusyOcrSlot
        {
            get { return _busyPairIndex; }
        }

        public int? BusyOcrGeneration
        {
            get { return _busyPairIndex.HasValue ? (int?)_busyOcrGeneration : null; }
        }

        public bool IsOcrWorkCurrent(int? slot, int? generation)
        {
            return slot.HasValue && generation.HasValue && _busyPairIndex == slot &&
                _busyOcrGeneration == generation.Value && GetSlotGeneration(slot.Value) == generation.Value;
        }

        public int? BusyOcrPairIndex
        {
            get
            {
                if (!_busyPairIndex.HasValue || _busyPairIndex.Value < 0)
                {
                    return null;
                }

                return _busyPairIndex;
            }
        }

        public ExtraPathBody DarkScreenBody
        {
            get
            {
                OverlayRect display = ResolveDarkScreenDisplay();
                bool visible = RecognitionRunning
                    && SubtitlesVisible
                    && display.IsValid
                    && !string.IsNullOrEmpty(_darkScreenContent);
                return new ExtraPathBody(
                    display,
                    _darkScreenHeader,
                    _darkScreenContent,
                    visible,
                    _darkScreenRecognitionOrder);
            }
        }

        public OverlayRect DarkScreenDisplay
        {
            get { return _darkScreenDisplay; }
        }

        public OverlayRect DialogueOptionDisplay
        {
            get { return _dialogueOptionDisplay; }
        }

        public bool DarkScreenScanOn
        {
            get { return _darkScreenScanOn; }
        }

        public bool DialogueOptionScanOn
        {
            get { return _dialogueOptionScanOn; }
        }

        public string AppliedGame
        {
            get { return _appliedGame; }
        }

        public bool AllowsDialogueOptionScan
        {
            get { return _dialogueOptionScanOn; }
        }

        public bool AllowsGenshinLocalVoice
        {
            get { return IsAppliedGenshin; }
        }

        public bool IsAppliedGenshin
        {
            get { return string.Equals(_appliedGame, "Genshin", StringComparison.Ordinal); }
        }

        public ExtraPathBody DialogueChoiceEcho
        {
            get
            {
                OverlayRect display = ResolveEchoDisplay();
                bool confirmed = !string.IsNullOrEmpty(_echoContent);
                string content = confirmed ? _echoContent : _dialogueHoverContent;
                bool visible = RecognitionRunning
                    && SubtitlesVisible
                    && display.IsValid
                    && !string.IsNullOrEmpty(content);
                return new ExtraPathBody(
                    display,
                    string.Empty,
                    content,
                    visible,
                    confirmed ? _echoRecognitionOrder : _dialogueHoverOrder,
                    followsVoicePrimary: !_dialogueOptionDisplay.IsValid);
            }
        }

        public bool HasValidCapture
        {
            get
            {
                int engineCount = Math.Min(EnginePairCap, _pairs.Count);
                for (int i = 0; i < engineCount; i++)
                {
                    if (_pairs[i].Capture.IsValid)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public IReadOnlyList<PairSubtitleBody> PairBodies
        {
            get
            {
                var bodies = new PairSubtitleBody[_pairs.Count];
                for (int i = 0; i < _pairs.Count; i++)
                {
                    OverlayRect display = _pairs[i].Display;
                    string content = _contents[i];
                    bool visible = RecognitionRunning
                        && SubtitlesVisible
                        && display.IsValid
                        && !string.IsNullOrEmpty(content);
                    bodies[i] = new PairSubtitleBody(
                        i,
                        display,
                        _headers[i],
                        content,
                        visible,
                        _recognitionOrders[i]);
                }

                return bodies;
            }
        }

        public IReadOnlyList<OverlayRect> HintDisplayCandidates
        {
            get
            {
                var candidates = new List<OverlayRect>(_pairs.Count);
                int primaryIndex = IndexOfPair(VoicePrimaryId);
                if (primaryIndex >= 0)
                {
                    candidates.Add(_pairs[primaryIndex].Display);
                }

                for (int i = 0; i < _pairs.Count; i++)
                {
                    if (i != primaryIndex)
                    {
                        candidates.Add(_pairs[i].Display);
                    }
                }

                return candidates;
            }
        }

        public event EventHandler PreviewChanged;

        public event EventHandler AdjustChanged;

        public IReadOnlyList<RegionOutline> PreviewOutlines
        {
            get { return _previewOutlines; }
        }

        public IReadOnlyList<RegionOutline> AdjustOutlines
        {
            get { return _adjustOutlines; }
        }

        public OverlayAdjustTarget ArmedTarget { get; private set; }

        public int ArmedPairId { get; private set; }

        public bool IsClickThrough
        {
            get { return ArmedTarget == OverlayAdjustTarget.None; }
        }

        public int ArmedPairIndex
        {
            get { return IndexOfPair(ArmedPairId); }
        }

        public bool RecognitionRunning { get; private set; }

        public bool SubtitlesVisible { get; private set; }

        public int SubtitleIdleTimeoutSeconds
        {
            get { return _subtitleIdleTimeoutSeconds; }
        }

        public int VoicePrimaryId { get; private set; }

        public bool AddInProgress { get; private set; }

        public bool LegacyRegion2ReviewPending { get; private set; }

        public int LegacyRegion2ReviewPairId { get; private set; }

        public bool VoicePlaybackActive { get; private set; }

        public int VoicePlaybackToken { get; private set; }

        public void PreviewCaptureRegion(bool hasCaptureRegion)
        {
            PreviewCaptureRegion(hasCaptureRegion, darkScreenScanOn: false);
        }

        public void PreviewCaptureRegion(bool hasCaptureRegion, bool darkScreenScanOn)
        {
            Tick();
            if (!hasCaptureRegion)
            {
                WriteOperatorAction(OperatorJob.Preview, null, HintResourceCaptureRegionMissing);
                ClearPreview();
                return;
            }

            BuildPreviewOutlines(darkScreenScanOn);
            _previewExpiresAt = _utcNow().AddMilliseconds(PreviewDurationMs);
            PreviewChanged?.Invoke(this, EventArgs.Empty);
        }

        public bool TryToggleRegionAdjust(int pairId)
        {
            Tick();
            int index = IndexOfPair(pairId);
            if (index < 0 ||
                (!_pairs[index].Capture.IsValid && !_pairs[index].Display.IsValid))
            {
                RegionAdjustTrace.ArmEntryRefused(
                    OverlayAdjustTarget.Pair,
                    pairId,
                    "index=" + index
                        + " captureValid=" + (index >= 0 && _pairs[index].Capture.IsValid)
                        + " displayValid=" + (index >= 0 && _pairs[index].Display.IsValid));
                return false;
            }

            if (ArmedTarget == OverlayAdjustTarget.Pair && ArmedPairId == pairId)
            {
                ClearArm();
                return true;
            }

            Arm(OverlayAdjustTarget.Pair, pairId);
            return true;
        }

        public bool TryToggleDarkScreenDisplayAdjust()
        {
            Tick();
            if (!_darkScreenDisplay.IsValid)
            {
                RegionAdjustTrace.ArmEntryRefused(
                    OverlayAdjustTarget.DarkScreenDisplay,
                    0,
                    "displayValid=False rect=" + _darkScreenDisplay.ToCsv());
                return false;
            }

            if (ArmedTarget == OverlayAdjustTarget.DarkScreenDisplay)
            {
                ClearArm();
                return true;
            }

            Arm(OverlayAdjustTarget.DarkScreenDisplay, 0);
            return true;
        }

        public bool TryToggleDialogueOptionDisplayAdjust()
        {
            Tick();
            if (!_dialogueOptionDisplay.IsValid)
            {
                RegionAdjustTrace.ArmEntryRefused(
                    OverlayAdjustTarget.DialogueOptionDisplay,
                    0,
                    "displayValid=False rect=" + _dialogueOptionDisplay.ToCsv());
                return false;
            }

            if (ArmedTarget == OverlayAdjustTarget.DialogueOptionDisplay)
            {
                ClearArm();
                return true;
            }

            Arm(OverlayAdjustTarget.DialogueOptionDisplay, 0);
            return true;
        }

        public void CancelRegionAdjust()
        {
            Tick();
            ClearArm();
        }

        public void SetSubtitleIdleTimeoutSeconds(int seconds)
        {
            _subtitleIdleTimeoutSeconds = ClampSubtitleIdleTimeoutSeconds(seconds);
            Tick();
        }

        public static int ClampSubtitleIdleTimeoutSeconds(int seconds)
        {
            if (seconds < MinSubtitleIdleTimeoutSeconds)
            {
                return MinSubtitleIdleTimeoutSeconds;
            }

            if (seconds > MaxSubtitleIdleTimeoutSeconds)
            {
                return MaxSubtitleIdleTimeoutSeconds;
            }

            return seconds;
        }

        public void Tick()
        {
            ExpireHintIfNeeded();
            ExpirePreviewIfNeeded();
            ExpireEchoIfNeeded();
            ExpireIdleSubtitlesIfNeeded();
            TryStartNextOcr();
        }

        public void NoteVoicePlaybackEnded()
        {
            VoicePlaybackActive = false;
            ClearPendingVoiceLog();
        }

        public void SetCapture(int pairIndex, OverlayRect capture)
        {
            if (pairIndex < 0 || pairIndex >= SettingsPairCap)
            {
                return;
            }

            EnsurePairSlot(pairIndex);
            OverlayRect nextCapture = capture ?? OverlayRect.Invalid;
            _pairs[pairIndex] = new RegionPair(_pairs[pairIndex].Id, nextCapture, _pairs[pairIndex].Display);
            if (!HasValidCapture) CancelDialogueButton();
            RegionAdjustTrace.CaptureSet(OverlayAdjustTarget.Pair, _pairs[pairIndex].Id, nextCapture);
            PersistPairs();
            if (ArmedPairId == _pairs[pairIndex].Id)
            {
                RebuildAdjustOutlines();
            }
        }

        public void AcknowledgeLegacyRegion2Review()
        {
            if (!LegacyRegion2ReviewPending && LegacyRegion2ReviewPairId == 0)
            {
                return;
            }

            LegacyRegion2ReviewPending = false;
            LegacyRegion2ReviewPairId = 0;
            PersistLegacyRegion2ReviewState();
        }

        public void SetDisplay(int pairIndex, OverlayRect display)
        {
            SetDisplayCore(pairIndex, display, persist: true);
        }

        public void PreviewDisplay(int pairIndex, OverlayRect display)
        {
            SetDisplayCore(pairIndex, display, persist: false);
        }

        public void CommitDisplay(int pairIndex)
        {
            if (pairIndex < 0 || pairIndex >= _pairs.Count)
            {
                return;
            }

            PersistPairs();
        }

        private void SetDisplayCore(int pairIndex, OverlayRect display, bool persist)
        {
            if (pairIndex < 0 || pairIndex >= _pairs.Count)
            {
                return;
            }

            OverlayRect nextDisplay = display ?? OverlayRect.Invalid;
            RegionPair current = _pairs[pairIndex];
            _pairs[pairIndex] = new RegionPair(current.Id, current.Capture, nextDisplay);
            RegionAdjustTrace.DisplaySet(OverlayAdjustTarget.Pair, current.Id, nextDisplay);
            if (persist)
            {
                PersistPairs();
            }
            if (ArmedPairId == current.Id)
            {
                if (!nextDisplay.IsValid)
                {
                    ClearArm();
                }
                else
                {
                    RebuildAdjustOutlines();
                }
            }
        }

        public bool TryStartAdd()
        {
            if (AddInProgress || _pairs.Count >= SettingsPairCap)
            {
                return false;
            }

            AddInProgress = true;
            _addCapture = OverlayRect.Invalid;
            _addDisplay = OverlayRect.Invalid;
            return true;
        }

        public void SetAddCapture(OverlayRect capture)
        {
            if (!AddInProgress)
            {
                return;
            }

            _addCapture = capture ?? OverlayRect.Invalid;
        }

        public void SetAddDisplay(OverlayRect display)
        {
            if (!AddInProgress)
            {
                return;
            }

            _addDisplay = display ?? OverlayRect.Invalid;
        }

        public void AbortAdd()
        {
            ClearAddState();
        }

        public bool TryCommitAdd()
        {
            if (!AddInProgress || _pairs.Count >= SettingsPairCap)
            {
                return false;
            }

            int id = AllocateId();
            _pairs.Add(new RegionPair(id, _addCapture, _addDisplay));
            if (VoicePrimaryId == 0)
            {
                VoicePrimaryId = id;
            }

            SyncPairRuntime();
            ClearAddState();
            PersistPairs();
            return true;
        }

        public void DeletePair(int id)
        {
            int index = IndexOfPair(id);
            if (index < 0)
            {
                return;
            }

            bool wasPendingReviewPair = LegacyRegion2ReviewPending
                && LegacyRegion2ReviewPairId == id;
            bool wasPrimary = VoicePrimaryId == id;
            bool wasArmed = ArmedPairId == id;
            RemovePairAt(index);
            if (!HasValidCapture) CancelDialogueButton();
            if (wasPrimary)
            {
                VoicePrimaryId = _pairs.Count == 0 ? 0 : _pairs[0].Id;
            }

            PersistPairs();
            if (LegacyRegion2ReviewPending
                && (wasPendingReviewPair
                    || _pairs.Count == 0
                    || IndexOfPair(LegacyRegion2ReviewPairId) < 0))
            {
                AcknowledgeLegacyRegion2Review();
            }

            if (wasArmed)
            {
                ClearArm();
            }
            else if (ArmedPairId != 0)
            {
                RebuildAdjustOutlines();
                AdjustChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public void SetVoicePrimary(int id)
        {
            if (IndexOfPair(id) < 0)
            {
                return;
            }

            VoicePrimaryId = id;
            PersistPairs();
        }

        public void SetDarkScreenDisplay(OverlayRect display)
        {
            _darkScreenDisplay = display ?? OverlayRect.Invalid;
            RegionAdjustTrace.DisplaySet(
                OverlayAdjustTarget.DarkScreenDisplay,
                0,
                _darkScreenDisplay);
            _pairStore?.WriteDarkScreenDisplay(_darkScreenDisplay);
            RefreshArmedExtraPath(OverlayAdjustTarget.DarkScreenDisplay, _darkScreenDisplay);
        }

        public void ClearDarkScreenDisplay()
        {
            SetDarkScreenDisplay(OverlayRect.Invalid);
        }

        public void SetDialogueOptionDisplay(OverlayRect display)
        {
            _dialogueOptionDisplay = display ?? OverlayRect.Invalid;
            RegionAdjustTrace.DisplaySet(
                OverlayAdjustTarget.DialogueOptionDisplay,
                0,
                _dialogueOptionDisplay);
            _pairStore?.WriteDialogueOptionDisplay(_dialogueOptionDisplay);
            RefreshArmedExtraPath(OverlayAdjustTarget.DialogueOptionDisplay, _dialogueOptionDisplay);
        }

        public void ClearDialogueOptionDisplay()
        {
            SetDialogueOptionDisplay(OverlayRect.Invalid);
        }

        public void SetDarkScreenScan(bool enabled)
        {
            _darkScreenScanOn = enabled;
            if (!enabled)
            {
                if (ArmedTarget == OverlayAdjustTarget.DarkScreenDisplay)
                {
                    CancelRegionAdjust();
                }

                ClearDarkScreen();
                RemoveQueuedSlot(DarkScreenOcrSlot);
            }

            _pairStore?.WriteDarkScreenScan(enabled);
        }

        public void SetDialogueOptionScan(bool enabled)
        {
            _dialogueOptionScanOn = enabled;
            if (!enabled)
            {
                if (ArmedTarget == OverlayAdjustTarget.DialogueOptionDisplay)
                {
                    CancelRegionAdjust();
                }

                CancelDialogueButton();
                ClearEcho();
            }

            _pairStore?.WriteDialogueOptionScan(enabled);
        }

        public void ApplyGame(string game)
        {
            string normalized = OverlayLayoutPersistence.NormalizeGame(game);
            if (string.Equals(_appliedGame, normalized, StringComparison.Ordinal))
            {
                return;
            }

            PersistPairs();
            // Extra paths are saved by their own setters. Switching games
            // must never count as an explicit dialogue opt-in.
            _appliedGame = normalized;
            SetDialogueLanguages(null, null, null);
            if (_pairStore != null)
            {
                _pairStore.SwitchGame(normalized);
            }

            LoadPairs();
            ClearInFlightOverlayState();
            _matchCache.Clear();
        }

        internal bool TryGetCachedMatch(string ocrText,
            out (string Header, string Content, string Key, string Original) match)
        {
            return _matchCache.TryGetValue(ocrText, out match);
        }

        internal void RememberMatch(string ocrText, string header, string content, string key, string original)
        {
            if (!string.IsNullOrEmpty(ocrText))
                _matchCache.AddOrUpdate(ocrText, (header, content, key, original));
        }

        public bool TryGetVoicePrimaryCapture(out int pairIndex, out OverlayRect capture)
        {
            pairIndex = IndexOfPair(VoicePrimaryId);
            if (pairIndex < 0)
            {
                capture = OverlayRect.Invalid;
                return false;
            }

            capture = _pairs[pairIndex].Capture;
            return capture.IsValid;
        }

        public VoicePlayRequest TakeVoicePlayRequest()
        {
            VoicePlayRequest request = _pendingVoicePlay;
            _pendingVoicePlay = null;
            return request;
        }

        public void ClearCapture(int pairIndex)
        {
            if (pairIndex < 0 || pairIndex >= _pairs.Count)
            {
                return;
            }

            _pairs[pairIndex] = new RegionPair(_pairs[pairIndex].Id, OverlayRect.Invalid, _pairs[pairIndex].Display);
            if (!HasValidCapture) CancelDialogueButton();
            PersistPairs();
        }

        public OverlayRect GetCapture(int pairIndex)
        {
            if (pairIndex < 0 || pairIndex >= _pairs.Count)
            {
                return OverlayRect.Invalid;
            }

            return _pairs[pairIndex].Capture;
        }

        public OverlayRect GetDisplay(int pairIndex)
        {
            if (pairIndex < 0 || pairIndex >= _pairs.Count)
            {
                return OverlayRect.Invalid;
            }

            return _pairs[pairIndex].Display;
        }

        public void ClearPairSubtitleContent(int pairIndex)
        {
            ClearPairSubtitleBody(pairIndex);
        }

        public void Beat(params PairFrameSample[] samples)
        {
            Beat(ExtraPathSample.None, samples);
        }

        public void Beat(ExtraPathSample extra, params PairFrameSample[] samples)
        {
            ExpireHintIfNeeded();
            ExpirePreviewIfNeeded();
            ExpireEchoIfNeeded();
            ExpireIdleSubtitlesIfNeeded();
            ApplyExtraPathSample(extra);
            int engineCount = Math.Min(EnginePairCap, _pairs.Count);
            for (int i = 0; i < engineCount; i++)
            {
                if (!_pairs[i].Capture.IsValid)
                {
                    continue;
                }

                if (samples == null || i >= samples.Length || samples[i] == null)
                {
                    continue;
                }

                PairFrameSample sample = samples[i];
                if (sample.Empty && sample.Stable)
                {
                    ClearPairSubtitle(i);
                    continue;
                }

                if (sample.Changed && !sample.Empty)
                {
                    EnqueueOcr(i);
                }
            }

            TryStartNextOcr();
        }

        public void RequestAutoRegionOcr()
        {
            if (!RecognitionRunning ||
                _busyPairIndex == AutoRegionOcrSlot ||
                _ocrQueue.Contains(AutoRegionOcrSlot))
            {
                return;
            }

            _autoRegionGeneration++;
            EnqueueOcr(AutoRegionOcrSlot);
            TryStartNextOcr();
        }

        public void CancelQueuedAutoRegionOcr()
        {
            RemoveQueuedSlot(AutoRegionOcrSlot);
        }

        public void InvalidateAutoRegionOcr()
        {
            _autoRegionGeneration++;
            RemoveQueuedSlot(AutoRegionOcrSlot);
        }

        public bool IsAutoRegionOcrCurrent(int generation)
        {
            return RecognitionRunning &&
                _busyPairIndex == AutoRegionOcrSlot &&
                _busyOcrGeneration == generation &&
                _autoRegionGeneration == generation;
        }

        public bool IsAutoRegionOcrCurrent(
            int generation,
            int expectedPrimaryPairId,
            OverlayRect expectedPrimaryCapture)
        {
            if (!IsAutoRegionOcrCurrent(generation))
            {
                return false;
            }

            int pairIndex = IndexOfPair(VoicePrimaryId);
            if (pairIndex < 0 && _pairs.Count > 0)
            {
                pairIndex = 0;
            }
            if (pairIndex < 0)
            {
                return expectedPrimaryPairId == 0 && _pairs.Count == 0;
            }

            RegionPair current = _pairs[pairIndex];
            return current.Id == expectedPrimaryPairId &&
                SameRect(current.Capture, expectedPrimaryCapture ?? OverlayRect.Invalid);
        }

        public void CompleteAutoRegionOcr(int generation)
        {
            // Invalidation prevents the result from being applied, but the matching
            // worker still owns the slot until its completion path releases it.
            if (_busyPairIndex == AutoRegionOcrSlot &&
                _busyOcrGeneration == generation)
            {
                ReleaseBusySlot();
            }
        }

        public bool ApplyAutoDetectedRegion(
            int generation,
            int expectedPrimaryPairId,
            OverlayRect expectedPrimaryCapture,
            OverlayRect capture,
            OverlayRect defaultDisplay)
        {
            if (!IsAutoRegionOcrCurrent(generation, expectedPrimaryPairId, expectedPrimaryCapture) ||
                capture == null ||
                !capture.IsValid)
            {
                return false;
            }

            int pairIndex = IndexOfPair(VoicePrimaryId);
            if (pairIndex < 0 && _pairs.Count > 0)
            {
                pairIndex = 0;
            }

            bool createdPrimaryPair = pairIndex < 0;
            if (createdPrimaryPair)
            {
                if (expectedPrimaryPairId != 0 || _pairs.Count != 0)
                {
                    return false;
                }

                pairIndex = 0;
                EnsurePairSlot(pairIndex);
            }

            RegionPair current = _pairs[pairIndex];
            if (!createdPrimaryPair &&
                (current.Id != expectedPrimaryPairId ||
                 !SameRect(current.Capture, expectedPrimaryCapture ?? OverlayRect.Invalid)))
            {
                return false;
            }

            if (SameRect(current.Capture, capture) && current.Display.IsValid)
            {
                return false;
            }

            // The capture rectangle tracks where the game's subtitle appears;
            // the display rectangle is the user's chosen overlay location.
            // Repairing the capture region must not move the translated subtitle.
            OverlayRect display = current.Display.IsValid
                ? current.Display
                : (defaultDisplay ?? OverlayRect.Invalid);
            _pairs[pairIndex] = new RegionPair(current.Id, capture, display);
            if (pairIndex < _pairGenerations.Count)
            {
                _pairGenerations[pairIndex]++;
            }

            RemoveQueuedSlot(pairIndex);
            SyncPairRuntime();
            PersistPairs();
            if (ArmedPairId == current.Id)
            {
                RebuildAdjustOutlines();
            }

            return true;
        }

        private static bool SameRect(OverlayRect left, OverlayRect right)
        {
            return left != null && right != null
                && left.X == right.X
                && left.Y == right.Y
                && left.Width == right.Width
                && left.Height == right.Height;
        }

        public void CompleteOcr(
            bool miss,
            string content = null,
            string header = null,
            string ocrText = null,
            string original = null,
            bool matchMiss = false)
        {
            ExpireHintIfNeeded();
            ExpirePreviewIfNeeded();
            ExpireEchoIfNeeded();
            ExpireIdleSubtitlesIfNeeded();
            if (!_busyPairIndex.HasValue)
            {
                return;
            }

            int busy = _busyPairIndex.Value;
            if (_busyOcrGeneration != GetSlotGeneration(busy))
            {
                ReleaseBusySlot();
                return;
            }

            if (busy == AutoRegionOcrSlot)
            {
                ReleaseBusySlot();
                return;
            }

            WritePipelineForSlot(
                busy,
                miss,
                content,
                ocrText,
                original,
                matchMiss,
                IsRepeatResult(busy, miss, matchMiss, header, content, ocrText, original));
            if (busy == DarkScreenOcrSlot)
            {
                ApplyDarkScreenResult(miss, matchMiss, header, content, ocrText, original);
                return;
            }

            if (busy == DialogueOptionsOcrSlot)
            {
                if (_dialogueOptionsActive)
                {
                    _lastDialogueOptionsResult = DialogueOptionsRecognitionResult(
                        miss,
                        matchMiss,
                        header,
                        content,
                        ocrText,
                        original);
                }

                ReleaseBusySlot();
                return;
            }

            ApplyPairResult(busy, miss, content, header, ocrText, original, matchMiss);
        }

        public void ApplyPairResult(
            int pairIndex,
            bool miss,
            string content = null,
            string header = null,
            string ocrText = null,
            string original = null,
            bool matchMiss = false,
            bool force = false)
        {
            if (pairIndex < 0 || pairIndex >= _pairs.Count)
            {
                return;
            }

            // Force-refresh bypasses CompleteOcr, so write its pipeline row here
            // before EmitVoicePlayRequest records the row that will receive Voice.
            if (force)
            {
                WritePipelineForSlot(
                    pairIndex,
                    miss,
                    content,
                    ocrText,
                    original,
                    matchMiss,
                    isRepeat: false);
            }

            PairRecognitionResult result = PairRecognitionResult.From(miss, matchMiss, header, content, ocrText, original);
            bool folded = !force && result.SameAs(_displayedResults[pairIndex]);
            if (!(miss && force))
            {
                // A forced detection miss writes no recognition row.
                _lastResults[pairIndex] = result;
            }

            if (!miss && !matchMiss && !folded)
            {
                // A match miss has no subtitle to apply: a partial line mid-typewriter
                // cannot match yet, so the display keeps what it shows until the region
                // goes empty-stable or a new match lands.
                _displayedResults[pairIndex] = result;
                _headers[pairIndex] = header ?? string.Empty;
                _contents[pairIndex] = content ?? string.Empty;
                _recognitionSequence++;
                _recognitionOrders[pairIndex] = _recognitionSequence;
                NotePairApplied(pairIndex);
                if (_pairs[pairIndex].Id == VoicePrimaryId)
                {
                    EmitVoicePlayRequest(pairIndex);
                }
            }

            if (_busyPairIndex == pairIndex)
            {
                _busyPairIndex = null;
                TryStartNextOcr();
            }
        }

        private bool IsRepeatResult(
            int pairIndex,
            bool miss,
            bool matchMiss,
            string header,
            string content,
            string ocrText,
            string original)
        {
            if (pairIndex == DarkScreenOcrSlot)
            {
                return PairRecognitionResult
                    .From(miss, matchMiss, header, content, ocrText, original)
                    .SameAs(_lastDarkScreenResult);
            }

            if (pairIndex == DialogueOptionsOcrSlot)
            {
                return DialogueOptionsRecognitionResult(miss, matchMiss, header, content, ocrText, original)
                    .SameAs(_lastDialogueOptionsResult);
            }

            if (pairIndex < 0 || pairIndex >= _lastResults.Count)
            {
                return false;
            }

            return PairRecognitionResult
                .From(miss, matchMiss, header, content, ocrText, original)
                .SameAs(_lastResults[pairIndex]);
        }

        // Without a pack match only the OCR text can identify the option.
        private static PairRecognitionResult DialogueOptionsRecognitionResult(
            bool miss,
            bool matchMiss,
            string header,
            string content,
            string ocrText,
            string original)
        {
            if (!miss
                && !matchMiss
                && string.IsNullOrEmpty(header)
                && string.IsNullOrEmpty(content))
            {
                return PairRecognitionResult.From(false, true, null, null, ocrText, null);
            }

            return PairRecognitionResult.From(miss, matchMiss, header, content, ocrText, original);
        }

        public int EngineOcrIntervalMs
        {
            get { return Math.Max(EngineFloorOcrIntervalMs, _storedMs); }
        }

        public OcrIntervalSettingsView OpenOcrIntervalSettings()
        {
            return new OcrIntervalSettingsView(this, _storedMs);
        }

        internal void ApplyCommittedOcrInterval(int milliseconds)
        {
            _storedMs = milliseconds;
            _store.Write(milliseconds);
        }

        public SubtitleIdleTimeoutSettingsView OpenSubtitleIdleTimeoutSettings()
        {
            return new SubtitleIdleTimeoutSettingsView(this, _subtitleIdleTimeoutSeconds);
        }

        internal void ApplyCommittedSubtitleIdleTimeout(int seconds)
        {
            seconds = ClampSubtitleIdleTimeoutSeconds(seconds);
            _subtitleIdleTimeoutSeconds = seconds;
            if (_idleTimeoutStore != null)
            {
                _idleTimeoutStore.Write(seconds);
            }

            Tick();
        }

        private void LoadPairs()
        {
            _pairs.Clear();
            LegacyRegion2ReviewPending = false;
            LegacyRegion2ReviewPairId = 0;
            if (_pairStore == null)
            {
                _nextPairId = 1;
                VoicePrimaryId = 0;
                LoadExtraPathDisplays();
                return;
            }

            _nextPairId = _pairStore.ReadNextPairId();
            VoicePrimaryId = _pairStore.ReadVoicePrimaryId();

            ILegacyRegion2ReviewStore reviewStore = _pairStore as ILegacyRegion2ReviewStore;
            if (reviewStore != null)
            {
                LegacyRegion2ReviewPending = reviewStore.ReadLegacyRegion2ReviewPending();
            }

            ILegacyRegion2ReviewPairStore reviewPairStore = _pairStore as ILegacyRegion2ReviewPairStore;
            if (reviewPairStore != null)
            {
                LegacyRegion2ReviewPairId = reviewPairStore.ReadLegacyRegion2ReviewPairId();
            }

            IReadOnlyList<RegionPairRecord> stored = _pairStore.ReadPairs();
            bool wroteLegacy = false;
            bool truncated = false;
            bool migratedSecondRegion = false;
            if (stored != null && stored.Count > 0)
            {
                int count = Math.Min(SettingsPairCap, stored.Count);
                truncated = stored.Count > count;
                for (int i = 0; i < count; i++)
                {
                    _pairs.Add(FromRecord(stored[i]));
                }
            }
            else
            {
                LegacyMigrationResult migration = MigrateLegacy(_pairStore.ReadLegacy());
                if (migration.Pairs.Count > 0)
                {
                    _pairs.AddRange(migration.Pairs);
                    LegacyRegion2ReviewPending = migration.ReviewSecondRegion;
                    migratedSecondRegion = migration.ReviewSecondRegion;
                    wroteLegacy = true;
                }
            }

            SyncPairRuntime();
            bool identitiesChanged = EnsureIdentities();
            bool reviewStateChanged = false;
            if (LegacyRegion2ReviewPending)
            {
                if (LegacyRegion2ReviewPairId <= 0
                    && migratedSecondRegion
                    && _pairs.Count > 1)
                {
                    LegacyRegion2ReviewPairId = _pairs[1].Id;
                    reviewStateChanged = true;
                }
                else if (LegacyRegion2ReviewPairId <= 0
                    && _pairs.Count > 1)
                {
                    // Layouts written by the first migration implementation
                    // stored only the pending flag. The second pair was the
                    // migrated Region2, so repair its stable ID once.
                    LegacyRegion2ReviewPairId = _pairs[1].Id;
                    reviewStateChanged = true;
                }

                if (LegacyRegion2ReviewPairId <= 0
                    || IndexOfPair(LegacyRegion2ReviewPairId) < 0)
                {
                    LegacyRegion2ReviewPending = false;
                    LegacyRegion2ReviewPairId = 0;
                    reviewStateChanged = true;
                }
            }

            LoadExtraPathDisplays();
            if (wroteLegacy || identitiesChanged || truncated)
            {
                PersistPairs();
            }

            if (wroteLegacy || reviewStateChanged)
            {
                PersistLegacyRegion2ReviewState();
            }
        }

        private void PersistLegacyRegion2ReviewState()
        {
            ILegacyRegion2ReviewStore reviewStore = _pairStore as ILegacyRegion2ReviewStore;
            if (reviewStore != null)
            {
                reviewStore.WriteLegacyRegion2ReviewPending(LegacyRegion2ReviewPending);
            }

            ILegacyRegion2ReviewPairStore reviewPairStore = _pairStore as ILegacyRegion2ReviewPairStore;
            if (reviewPairStore != null)
            {
                reviewPairStore.WriteLegacyRegion2ReviewPairId(
                    LegacyRegion2ReviewPending ? LegacyRegion2ReviewPairId : 0);
            }
        }

        private void LoadExtraPathDisplays()
        {
            _darkScreenDisplay = OverlayRect.Invalid;
            _dialogueOptionDisplay = OverlayRect.Invalid;
            _darkScreenScanOn = true;
            _dialogueOptionScanOn = false;
            if (_pairStore == null)
            {
                return;
            }

            OverlayRect darkScreen = _pairStore.ReadDarkScreenDisplay();
            _darkScreenDisplay = darkScreen ?? OverlayRect.Invalid;
            OverlayRect dialogueOption = _pairStore.ReadDialogueOptionDisplay();
            _dialogueOptionDisplay = dialogueOption ?? OverlayRect.Invalid;
            _darkScreenScanOn = _pairStore.ReadDarkScreenScan();
            _dialogueOptionScanOn = _pairStore.ReadDialogueOptionScan();
        }

        private OverlayRect ResolveDarkScreenDisplay()
        {
            if (_darkScreenDisplay.IsValid)
            {
                return _darkScreenDisplay;
            }

            return _darkScreenBand;
        }

        private OverlayRect ResolveEchoDisplay()
        {
            if (_dialogueOptionDisplay.IsValid)
            {
                return _dialogueOptionDisplay;
            }

            int index = IndexOfPair(VoicePrimaryId);
            if (index < 0)
            {
                return OverlayRect.Invalid;
            }

            return _pairs[index].Display;
        }

        private void PersistPairs()
        {
            if (_pairStore == null)
            {
                return;
            }

            var records = new List<RegionPairRecord>(_pairs.Count);
            foreach (RegionPair pair in _pairs)
            {
                records.Add(ToRecord(pair));
            }

            _pairStore.WritePairs(records);
            _pairStore.WriteVoicePrimaryId(VoicePrimaryId);
            _pairStore.WriteNextPairId(_nextPairId);
        }

        private sealed class LegacyMigrationResult
        {
            public List<RegionPair> Pairs { get; } = new List<RegionPair>();

            public bool ReviewSecondRegion { get; set; }
        }

        private static LegacyMigrationResult MigrateLegacy(LegacyRegionSlots legacy)
        {
            var result = new LegacyMigrationResult();
            if (legacy == null)
            {
                return result;
            }

            OverlayRect primaryCapture;
            bool hasPrimary = OverlayRect.TryParse(legacy.Region, out primaryCapture);
            OverlayRect secondCapture;
            bool hasSecond = OverlayRect.TryParse(legacy.Region2, out secondCapture);

            bool secondOverlapsPrimary = hasPrimary && hasSecond && Overlaps(primaryCapture, secondCapture);

            if (hasPrimary)
            {
                OverlayRect display = primaryCapture.Offset(legacy.PadHorizontal, legacy.PadVertical);
                result.Pairs.Add(new RegionPair(0, primaryCapture, display));
            }
            else if (hasSecond)
            {
                result.Pairs.Add(new RegionPair(0, OverlayRect.Invalid, OverlayRect.Invalid));
            }

            if (hasSecond && !secondOverlapsPrimary)
            {
                result.Pairs.Add(new RegionPair(0, secondCapture, OverlayRect.Invalid));
                result.ReviewSecondRegion = true;
            }

            return result;
        }

        private static bool Overlaps(OverlayRect left, OverlayRect right)
        {
            if (left == null || right == null || !left.IsValid || !right.IsValid)
            {
                return false;
            }

            long leftRight = (long)left.X + left.Width;
            long rightRight = (long)right.X + right.Width;
            long leftBottom = (long)left.Y + left.Height;
            long rightBottom = (long)right.Y + right.Height;
            return left.X < rightRight
                && right.X < leftRight
                && left.Y < rightBottom
                && right.Y < leftBottom;
        }

        private static RegionPair FromRecord(RegionPairRecord record)
        {
            if (record == null)
            {
                return new RegionPair(0, OverlayRect.Invalid, OverlayRect.Invalid);
            }

            return new RegionPair(
                record.Id,
                record.Capture ?? OverlayRect.Invalid,
                record.Display ?? OverlayRect.Invalid);
        }

        private static RegionPairRecord ToRecord(RegionPair pair)
        {
            return new RegionPairRecord
            {
                Id = pair.Id,
                Capture = pair.Capture,
                Display = pair.Display
            };
        }

        private void EnsurePairSlot(int pairIndex)
        {
            while (_pairs.Count <= pairIndex)
            {
                int id = AllocateId();
                _pairs.Add(new RegionPair(id, OverlayRect.Invalid, OverlayRect.Invalid));
                if (VoicePrimaryId == 0)
                {
                    VoicePrimaryId = id;
                }
            }

            SyncPairRuntime();
        }

        private bool EnsureIdentities()
        {
            bool dirty = false;
            int maxId = 0;
            for (int i = 0; i < _pairs.Count; i++)
            {
                if (_pairs[i].Id > maxId)
                {
                    maxId = _pairs[i].Id;
                }
            }

            if (_nextPairId < maxId + 1)
            {
                _nextPairId = maxId + 1;
                if (maxId > 0)
                {
                    dirty = true;
                }
            }

            if (_nextPairId < 1)
            {
                _nextPairId = 1;
            }

            for (int i = 0; i < _pairs.Count; i++)
            {
                if (_pairs[i].Id > 0)
                {
                    continue;
                }

                RegionPair current = _pairs[i];
                _pairs[i] = new RegionPair(AllocateId(), current.Capture, current.Display);
                dirty = true;
            }

            if (VoicePrimaryId != 0 && IndexOfPair(VoicePrimaryId) < 0)
            {
                VoicePrimaryId = _pairs.Count == 0 ? 0 : _pairs[0].Id;
                dirty = true;
            }

            if (VoicePrimaryId == 0 && _pairs.Count > 0)
            {
                VoicePrimaryId = _pairs[0].Id;
                dirty = true;
            }

            return dirty;
        }

        private int AllocateId()
        {
            if (_nextPairId < 1)
            {
                _nextPairId = 1;
            }

            int id = _nextPairId;
            _nextPairId++;
            return id;
        }

        private int IndexOfPair(int id)
        {
            if (id <= 0)
            {
                return -1;
            }

            for (int i = 0; i < _pairs.Count; i++)
            {
                if (_pairs[i].Id == id)
                {
                    return i;
                }
            }

            return -1;
        }

        private void ClearAddState()
        {
            AddInProgress = false;
            _addCapture = OverlayRect.Invalid;
            _addDisplay = OverlayRect.Invalid;
        }

        private void ClearInFlightOverlayState()
        {
            ClearAddState();
            ClearArm();
            ClearPreview();
            ClearDarkScreen();
            ClearEcho();
            ClearDialogueOptionsRecognition();
            _ocrQueue.Clear();
            _busyPairIndex = null;
            _autoRegionGeneration++;
            for (int i = 0; i < _headers.Count; i++)
            {
                ClearPairSubtitle(i);
                _recognitionOrders[i] = 0;
            }
        }

        private void RemovePairAt(int index)
        {
            _pairs.RemoveAt(index);
            if (index < _headers.Count)
            {
                _headers.RemoveAt(index);
                _contents.RemoveAt(index);
                _recognitionOrders.RemoveAt(index);
                _lastResults.RemoveAt(index);
                _displayedResults.RemoveAt(index);
                _pairLastAppliedAt.RemoveAt(index);
                _pairGenerations.RemoveAt(index);
            }

            if (_busyPairIndex.HasValue)
            {
                if (_busyPairIndex.Value == index)
                {
                    _busyPairIndex = null;
                    _busyOcrGeneration = 0;
                }
                else if (_busyPairIndex.Value > index)
                {
                    _busyPairIndex = _busyPairIndex.Value - 1;
                }
            }

            for (int i = _ocrQueue.Count - 1; i >= 0; i--)
            {
                if (_ocrQueue[i] == index)
                {
                    _ocrQueue.RemoveAt(i);
                }
                else if (_ocrQueue[i] > index)
                {
                    _ocrQueue[i]--;
                }
            }
        }

        private void EmitVoicePlayRequest(int pairIndex)
        {
            VoicePlaybackToken++;
            VoicePlaybackActive = true;
            _pendingVoicePlay = new VoicePlayRequest(
                _pairs[pairIndex].Id,
                _headers[pairIndex],
                _contents[pairIndex],
                VoicePlaybackToken);
            RememberVoiceLogRow(_pendingVoicePlay);
        }

        private void SyncPairRuntime()
        {
            while (_headers.Count < _pairs.Count)
            {
                _headers.Add(string.Empty);
                _contents.Add(string.Empty);
                _recognitionOrders.Add(0);
                _lastResults.Add(null);
                _displayedResults.Add(null);
                _pairLastAppliedAt.Add(null);
                _pairGenerations.Add(0);
            }

            if (_headers.Count > _pairs.Count)
            {
                int extra = _headers.Count - _pairs.Count;
                _headers.RemoveRange(_pairs.Count, extra);
                _contents.RemoveRange(_pairs.Count, extra);
                _recognitionOrders.RemoveRange(_pairs.Count, extra);
                _lastResults.RemoveRange(_pairs.Count, extra);
                _displayedResults.RemoveRange(_pairs.Count, extra);
                _pairLastAppliedAt.RemoveRange(_pairs.Count, extra);
                _pairGenerations.RemoveRange(_pairs.Count, extra);
            }
        }

        private void ApplyExtraPathSample(ExtraPathSample extra)
        {
            if (extra == null || extra == ExtraPathSample.None)
            {
                return;
            }

            if (extra.DialogueChoiceSelected && AllowsDialogueOptionScan)
            {
                ShowDialogueChoiceEcho(extra.DialogueChoiceContent);
            }

            if (extra.DialogueOptionsClosed)
            {
                CancelDialogueButton();
            }

            if (!HasValidCapture)
            {
                return;
            }

            int insertAt = 0;
            if (extra.DarkScreenObserved)
            {
                if (!extra.DarkScreenIsDark || !extra.DarkScreenHasCandidate)
                {
                    ClearDarkScreen();
                    RemoveQueuedSlot(DarkScreenOcrSlot);
                }
                else
                {
                    _darkScreenActive = true;
                    _darkScreenBand = extra.DarkScreenBand ?? OverlayRect.Invalid;
                    if (extra.DarkScreenNeedsOcr)
                    {
                        insertAt = EnqueueOcrAt(insertAt, DarkScreenOcrSlot);
                    }
                }
            }

            if (extra.DialogueOptionsNeedOcr && AllowsDialogueOptionScan)
            {
                _dialogueOptionsActive = true;
                insertAt = EnqueueOcrAt(insertAt, DialogueOptionsOcrSlot);
            }
        }

        private bool CanProcessDialogueButton => RecognitionRunning && AllowsDialogueOptionScan && HasValidCapture;

        internal void QueueDialogueButtonOcr()
        {
            if (!CanProcessDialogueButton) return;
            ApplyExtraPathSample(ExtraPathSample.DialogueOptionsReady());
            _dialoguePointerQueued = _ocrQueue.Contains(DialogueOptionsOcrSlot);
            TryStartNextOcr();
        }

        // The caller consumes a voice request only if this confirmation created it.
        internal bool ConfirmDialogueButton(string content, bool requestVoice, string original = null)
        {
            return CanProcessDialogueButton && !string.IsNullOrWhiteSpace(content) &&
                ShowDialogueChoiceEcho(content, requestVoice, queueAfterCurrent: true, original: original);
        }

        internal void CancelDialogueButton()
        {
            ClearDialogueOptionsRecognition();
            RemoveQueuedSlot(DialogueOptionsOcrSlot);
        }

        // Hover never queues speech or logs a selection. A confirmed choice keeps its full display time.
        public bool SetDialogueHoverPreview(string content) => SetDialogueHoverPreview(content, null);

        internal bool SetDialogueHoverPreview(string content, string original)
        {
            string preview = !string.IsNullOrWhiteSpace(content) && CanProcessDialogueButton &&
                SubtitlesVisible && ResolveEchoDisplay().IsValid ? FormatDialogueChoice(content) : string.Empty;
            // A cached row skips OCR. Refresh the favorite only on a target change, even
            // when two different source texts share a translation and need no redraw.
            if (preview.Length == 0 || _echoContent.Length != 0) original = null;
            if (original != _dialogueHoverOriginal || preview != _dialogueHoverContent)
            {
                _dialogueHoverOriginal = original;
                if (original != null) CaptureDialogue(original, content, updateLatest: true);
            }
            if (preview == _dialogueHoverContent) return false;
            _dialogueHoverContent = preview;
            _dialogueHoverOrder = preview.Length == 0 ? 0 : ++_recognitionSequence;
            return true;
        }

        private static string FormatDialogueChoice(string content)
        {
            string trimmed = content?.Trim() ?? string.Empty;
            return trimmed.Length == 0 || trimmed.StartsWith(DialogueChoiceEchoPrefix, StringComparison.Ordinal)
                ? trimmed : DialogueChoiceEchoPrefix + trimmed;
        }

        private bool ShowDialogueChoiceEcho(string content, bool requestVoice = true, bool queueAfterCurrent = false,
            string original = null)
        {
            CancelDialogueButton();
            string echo = FormatDialogueChoice(content);
            if (echo.Length > 0) WriteDialogueChoiceRow(echo, original, content);
            if (!HasValidCapture || !ResolveEchoDisplay().IsValid || echo.Length == 0)
            {
                ClearEcho();
                return false;
            }

            _echoContent = echo;
            _recognitionSequence++;
            _echoRecognitionOrder = _recognitionSequence;
            _echoExpiresAt = _utcNow().AddMilliseconds(DialogueChoiceEchoDurationMs);
            return requestVoice && EmitExtraPathVoice(string.Empty, _echoContent, queueAfterCurrent);
        }

        private void ApplyDarkScreenResult(
            bool miss,
            bool matchMiss,
            string header,
            string content,
            string ocrText,
            string original)
        {
            PairRecognitionResult result = PairRecognitionResult.From(
                miss,
                matchMiss,
                header,
                content,
                ocrText,
                original);
            // Dark-screen still re-applies same matched text (voice may replay after the
            // previous line ends); only a different recognition result is "newly applied"
            // for the idle clock, matching region-pair result fold.
            bool newlyApplied = !result.SameAs(_lastDarkScreenResult);

            // Path may have ended while OCR was in flight; do not re-seed after clear.
            if (_darkScreenActive)
            {
                _lastDarkScreenResult = result;
            }

            if (!miss && !matchMiss && _darkScreenActive)
            {
                _darkScreenHeader = header ?? string.Empty;
                _darkScreenContent = content ?? string.Empty;
                _recognitionSequence++;
                _darkScreenRecognitionOrder = _recognitionSequence;
                if (newlyApplied)
                {
                    NoteDarkScreenApplied();
                }

                EmitExtraPathVoice(_darkScreenHeader, _darkScreenContent);
            }

            ReleaseBusySlot();
        }

        private void ClearDarkScreen()
        {
            _darkScreenGeneration++;
            _darkScreenActive = false;
            _darkScreenBand = OverlayRect.Invalid;
            ClearDarkScreenSubtitleBody();
        }

        private void NotePairApplied(int pairIndex)
        {
            if (pairIndex < 0 || pairIndex >= _pairLastAppliedAt.Count)
            {
                return;
            }

            _pairLastAppliedAt[pairIndex] = _utcNow();
        }

        private void NoteDarkScreenApplied()
        {
            _darkScreenLastAppliedAt = _utcNow();
        }

        private void ClearPairSubtitle(int pairIndex)
        {
            ClearPairSubtitleBody(pairIndex);
            if (pairIndex < 0 || pairIndex >= _pairGenerations.Count)
            {
                return;
            }

            _pairGenerations[pairIndex]++;
            RemoveQueuedSlot(pairIndex);
        }

        private void ClearPairSubtitleBody(int pairIndex)
        {
            if (pairIndex < 0 || pairIndex >= _contents.Count)
            {
                return;
            }

            _headers[pairIndex] = string.Empty;
            _contents[pairIndex] = string.Empty;
            _lastResults[pairIndex] = null;
            _displayedResults[pairIndex] = null;
            if (pairIndex < _pairLastAppliedAt.Count)
            {
                _pairLastAppliedAt[pairIndex] = null;
            }
        }

        private void ClearDarkScreenSubtitleBody()
        {
            _darkScreenHeader = string.Empty;
            _darkScreenContent = string.Empty;
            _darkScreenRecognitionOrder = 0;
            _darkScreenLastAppliedAt = null;
            _lastDarkScreenResult = null;
        }

        private void ExpireIdleSubtitlesIfNeeded()
        {
            if (_subtitleIdleTimeoutSeconds <= 0)
            {
                return;
            }

            DateTime now = _utcNow();
            TimeSpan timeout = TimeSpan.FromSeconds(_subtitleIdleTimeoutSeconds);
            for (int i = 0; i < _pairLastAppliedAt.Count; i++)
            {
                DateTime? appliedAt = _pairLastAppliedAt[i];
                if (!appliedAt.HasValue)
                {
                    continue;
                }

                if (now - appliedAt.Value >= timeout)
                {
                    ClearPairSubtitleBody(i);
                }
            }

            if (_darkScreenLastAppliedAt.HasValue
                && now - _darkScreenLastAppliedAt.Value >= timeout)
            {
                ClearDarkScreenSubtitleBody();
            }
        }

        private void ClearDialogueOptionsRecognition()
        {
            SetDialogueHoverPreview(null);
            _dialogueOptionsGeneration++;
            _dialogueOptionsActive = false;
            _dialoguePointerQueued = false;
            _lastDialogueOptionsResult = null;
        }

        private void ClearEcho()
        {
            _echoContent = string.Empty;
            _echoRecognitionOrder = 0;
            _echoExpiresAt = null;
        }

        private void ExpireEchoIfNeeded()
        {
            if (_echoExpiresAt.HasValue && _utcNow() >= _echoExpiresAt.Value)
            {
                ClearEcho();
            }
        }

        private bool EmitExtraPathVoice(string header, string content, bool queueAfterCurrent = false)
        {
            // The audio player can queue a confirmed click behind already playing
            // speech. Do not consume or replace a request that hasn't reached it yet.
            if ((VoicePlaybackActive && !queueAfterCurrent) || _pendingVoicePlay != null || string.IsNullOrEmpty(content))
            {
                return false;
            }

            VoicePlaybackToken++;
            VoicePlaybackActive = true;
            _pendingVoicePlay = new VoicePlayRequest(0, header, content, VoicePlaybackToken, extraPath: true);
            RememberVoiceLogRow(_pendingVoicePlay);
            return true;
        }

        private void ReleaseBusySlot()
        {
            _busyPairIndex = null;
            _busyOcrGeneration = 0;
            TryStartNextOcr();
        }

        private int GetSlotGeneration(int slot)
        {
            if (slot == DarkScreenOcrSlot)
            {
                return _darkScreenGeneration;
            }

            if (slot == DialogueOptionsOcrSlot)
            {
                return _dialogueOptionsGeneration;
            }

            if (slot == AutoRegionOcrSlot)
            {
                return _autoRegionGeneration;
            }

            if (slot >= 0 && slot < _pairGenerations.Count)
            {
                return _pairGenerations[slot];
            }

            return 0;
        }

        private void EnqueueOcr(int pairIndex)
        {
            EnqueueOcrAt(_ocrQueue.Count, pairIndex);
        }

        private int EnqueueOcrAt(int insertAt, int slot)
        {
            // A cancelled hover still owns the worker until completion. Keep a newer
            // button queued so a fast click on another row isn't lost during that wait.
            if (_busyPairIndex == slot &&
                (slot != DialogueOptionsOcrSlot || _busyOcrGeneration == _dialogueOptionsGeneration))
            {
                return insertAt;
            }

            int existing = _ocrQueue.IndexOf(slot);
            if (existing >= 0)
            {
                if (existing != insertAt)
                {
                    _ocrQueue.RemoveAt(existing);
                    if (existing < insertAt)
                    {
                        insertAt--;
                    }

                    _ocrQueue.Insert(Math.Min(insertAt, _ocrQueue.Count), slot);
                }

                return insertAt + 1;
            }

            if (insertAt < 0)
            {
                insertAt = 0;
            }

            if (insertAt >= _ocrQueue.Count)
            {
                _ocrQueue.Add(slot);
            }
            else
            {
                _ocrQueue.Insert(insertAt, slot);
            }

            return insertAt + 1;
        }

        private void RemoveQueuedSlot(int slot)
        {
            for (int i = _ocrQueue.Count - 1; i >= 0; i--)
            {
                if (_ocrQueue[i] == slot)
                {
                    _ocrQueue.RemoveAt(i);
                }
            }
        }

        private void TryStartNextOcr()
        {
            if (_busyPairIndex.HasValue || _ocrQueue.Count == 0)
            {
                return;
            }

            // Explicit button interactions already have their own dwell and
            // retry timers. Do not make a click wait for another subtitle beat.
            if (_dialoguePointerQueued && _ocrQueue[0] == DialogueOptionsOcrSlot)
                _dialoguePointerQueued = false;
            else if (!TryBeginOcr())
            {
                return;
            }

            _busyPairIndex = _ocrQueue[0];
            _busyOcrGeneration = GetSlotGeneration(_busyPairIndex.Value);
            _ocrQueue.RemoveAt(0);
        }

        public bool TryBeginOcr()
        {
            if (_utcNow() - _lastOcrTime < TimeSpan.FromMilliseconds(EngineOcrIntervalMs))
            {
                return false;
            }

            _lastOcrTime = _utcNow();
            return true;
        }

        public void ResetOcrInterval()
        {
            _lastOcrTime = DateTime.MinValue;
        }

        private void ExpirePreviewIfNeeded()
        {
            if (_previewExpiresAt.HasValue && _utcNow() >= _previewExpiresAt.Value)
            {
                ClearPreview();
            }
        }

        private void BuildPreviewOutlines(bool darkScreenScanOn)
        {
            _previewOutlines.Clear();
            for (int i = 0; i < _pairs.Count; i++)
            {
                AddPairOutlines(_previewOutlines, i);
            }

            if (_darkScreenDisplay.IsValid)
            {
                _previewOutlines.Add(new RegionOutline(
                    0,
                    _darkScreenDisplay,
                    true,
                    RegionOutlineKind.DarkScreenDisplay));
            }
            else if (darkScreenScanOn && _darkScreenActive && _darkScreenBand.IsValid)
            {
                _previewOutlines.Add(new RegionOutline(
                    0,
                    _darkScreenBand,
                    false,
                    RegionOutlineKind.DarkScreenCandidate));
            }

            if (_dialogueOptionDisplay.IsValid)
            {
                _previewOutlines.Add(new RegionOutline(
                    0,
                    _dialogueOptionDisplay,
                    true,
                    RegionOutlineKind.DialogueOptionDisplay));
            }
        }

        private void AddPairOutlines(List<RegionOutline> outlines, int pairIndex)
        {
            RegionPair pair = _pairs[pairIndex];
            int ordinal = pairIndex + 1;
            if (pair.Capture.IsValid)
            {
                outlines.Add(new RegionOutline(ordinal, pair.Capture, false));
            }

            if (pair.Display.IsValid)
            {
                outlines.Add(new RegionOutline(ordinal, pair.Display, true));
            }
        }

        private void ClearPreview()
        {
            if (_previewOutlines.Count == 0 && !_previewExpiresAt.HasValue)
            {
                return;
            }

            _previewOutlines.Clear();
            _previewExpiresAt = null;
            PreviewChanged?.Invoke(this, EventArgs.Empty);
        }

        private void RebuildAdjustOutlines()
        {
            _adjustOutlines.Clear();
            if (ArmedTarget == OverlayAdjustTarget.Pair)
            {
                int index = IndexOfPair(ArmedPairId);
                if (index >= 0)
                {
                    AddPairOutlines(_adjustOutlines, index);
                }

                return;
            }

            if (ArmedTarget == OverlayAdjustTarget.DarkScreenDisplay && _darkScreenDisplay.IsValid)
            {
                _adjustOutlines.Add(new RegionOutline(
                    0,
                    _darkScreenDisplay,
                    true,
                    RegionOutlineKind.DarkScreenDisplay));
                return;
            }

            if (ArmedTarget == OverlayAdjustTarget.DialogueOptionDisplay && _dialogueOptionDisplay.IsValid)
            {
                _adjustOutlines.Add(new RegionOutline(
                    0,
                    _dialogueOptionDisplay,
                    true,
                    RegionOutlineKind.DialogueOptionDisplay));
            }
        }

        private void Arm(OverlayAdjustTarget target, int pairId)
        {
            ArmedTarget = target;
            ArmedPairId = pairId;
            RebuildAdjustOutlines();
            RegionAdjustTrace.ArmAccepted(target, pairId, _adjustOutlines.Count);
            for (int i = 0; i < _adjustOutlines.Count; i++)
            {
                RegionAdjustTrace.OutlineBuilt(_adjustOutlines[i]);
            }

            AdjustChanged?.Invoke(this, EventArgs.Empty);
        }

        private void RefreshArmedExtraPath(OverlayAdjustTarget target, OverlayRect display)
        {
            if (ArmedTarget != target)
            {
                return;
            }

            if (!display.IsValid)
            {
                ClearArm();
                return;
            }

            RebuildAdjustOutlines();
        }

        private void ClearArm()
        {
            if (ArmedTarget == OverlayAdjustTarget.None && ArmedPairId == 0 && _adjustOutlines.Count == 0)
            {
                return;
            }

            RegionAdjustTrace.ArmDismissed(ArmedTarget, ArmedPairId);
            ArmedTarget = OverlayAdjustTarget.None;
            ArmedPairId = 0;
            _adjustOutlines.Clear();
            AdjustChanged?.Invoke(this, EventArgs.Empty);
        }

        private enum PairResultKind
        {
            NoText,
            UnmatchedText,
            MatchedText
        }

        /// <summary>
        /// One pair's concluded recognition result: no text found, text the pack could
        /// not match (identified by its OCR text), or the matched subtitle (identified
        /// by header and content, so drifted OCR text that matches the same subtitle
        /// still concludes the same result).
        /// </summary>
        private sealed class PairRecognitionResult
        {
            private readonly PairResultKind _kind;
            private readonly string _identity;
            private readonly string _header;
            private readonly string _original;

            private PairRecognitionResult(PairResultKind kind, string identity, string header = null, string original = null)
            {
                _kind = kind;
                _identity = identity ?? string.Empty;
                _header = header ?? string.Empty;
                _original = original ?? string.Empty;
            }

            public static PairRecognitionResult From(
                bool miss,
                bool matchMiss,
                string header,
                string content,
                string ocrText,
                string original)
            {
                if (miss)
                {
                    return new PairRecognitionResult(PairResultKind.NoText, string.Empty);
                }

                if (matchMiss)
                {
                    return new PairRecognitionResult(PairResultKind.UnmatchedText, ocrText);
                }

                // Matched source text is stable across OCR noise and distinguishes
                // two lines (or speakers) translated to the same short phrase.
                return new PairRecognitionResult(PairResultKind.MatchedText, content, header, original);
            }

            public bool SameAs(PairRecognitionResult other)
            {
                if (other == null)
                {
                    return false;
                }

                return _kind == other._kind
                    && _header == other._header
                    && _original == other._original
                    && string.Equals(_identity, other._identity, StringComparison.Ordinal);
            }
        }
    }

    public sealed class OcrIntervalSettingsView
    {
        private readonly LiveOverlaySession _session;
        private int _rawMs;

        internal OcrIntervalSettingsView(LiveOverlaySession session, int rawMs)
        {
            _session = session;
            Show(rawMs);
        }

        public string BoxText { get; set; }

        public bool IsOutOfRange { get; private set; }

        public void Commit()
        {
            if (!int.TryParse(BoxText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                Show(_rawMs);
                return;
            }

            int clamped = parsed;
            if (clamped < LiveOverlaySession.UiMinOcrIntervalMs)
            {
                clamped = LiveOverlaySession.UiMinOcrIntervalMs;
            }
            else if (clamped > LiveOverlaySession.UiMaxOcrIntervalMs)
            {
                clamped = LiveOverlaySession.UiMaxOcrIntervalMs;
            }

            _session.ApplyCommittedOcrInterval(clamped);
            Show(clamped);
        }

        private void Show(int rawMs)
        {
            _rawMs = rawMs;
            BoxText = rawMs.ToString(CultureInfo.InvariantCulture);
            IsOutOfRange = rawMs < LiveOverlaySession.UiMinOcrIntervalMs
                || rawMs > LiveOverlaySession.UiMaxOcrIntervalMs;
        }
    }

    public sealed class SubtitleIdleTimeoutSettingsView
    {
        private readonly LiveOverlaySession _session;
        private int _rawSeconds;

        internal SubtitleIdleTimeoutSettingsView(LiveOverlaySession session, int rawSeconds)
        {
            _session = session;
            Show(rawSeconds);
        }

        public string BoxText { get; set; }

        public void Commit()
        {
            if (!int.TryParse(BoxText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                Show(_rawSeconds);
                return;
            }

            int clamped = LiveOverlaySession.ClampSubtitleIdleTimeoutSeconds(parsed);
            _session.ApplyCommittedSubtitleIdleTimeout(clamped);
            Show(clamped);
        }

        private void Show(int rawSeconds)
        {
            _rawSeconds = rawSeconds;
            BoxText = rawSeconds.ToString(CultureInfo.InvariantCulture);
        }
    }

    public sealed class VoicePlayRequest
    {
        public VoicePlayRequest(int pairId, string header, string content, int token)
            : this(pairId, header, content, token, extraPath: false)
        {
        }

        public VoicePlayRequest(int pairId, string header, string content, int token, bool extraPath)
        {
            PairId = pairId;
            Header = header ?? string.Empty;
            Content = content ?? string.Empty;
            Token = token;
            ExtraPath = extraPath;
        }

        public int PairId { get; }

        public string Header { get; }

        public string Content { get; }

        public int Token { get; }

        public bool ExtraPath { get; }
    }
}
