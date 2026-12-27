using System;
using System.Collections.Generic;
using System.Globalization;

namespace GI_Subtitles.Core.Overlay
{
    public sealed partial class LiveOverlaySession
    {
        public const int HintDurationMs = 2000;
        public const int MaxActivityLogRows = 2000;

        private const string HintResourceRecognitionRunning = "Hint_RecognitionRunning";
        private const string HintResourceRecognitionStopped = "Hint_RecognitionStopped";
        private const string HintResourceCaptureRegionBoxed = "Hint_CaptureRegionBoxed";
        private const string HintResourceSubtitlesHidden = "Hint_SubtitlesHidden";
        private const string HintResourceSubtitlesShown = "Hint_SubtitlesShown";
        private const string HintResourceRefreshed = "Hint_Refreshed";
        private const string HintResourceRefreshFoundNoText = "Hint_RefreshFoundNoText";
        private const string HintResourceVoiceSpeed = "Hint_VoiceSpeed";
        private const string HintResourceCaptureRegionMissing = "Hint_CaptureRegionMissing";

        private const string ResultResourceDetectionMiss = "ActivityLog_Result_DetectionMiss";
        private const string ResultResourceLanguagePackStart = "ActivityLog_Result_LanguagePackStart";
        private const string ResultResourceLanguagePackDone = "ActivityLog_Result_LanguagePackDone";
        private const string ResultResourceLanguagePackFailed = "ActivityLog_Result_LanguagePackFailed";

        private readonly List<ActivityLogRow> _activityLog = new List<ActivityLogRow>();
        private DateTime? _hintExpiresAt;
        // Confirmations can share a playback generation while an earlier
        // option is still downloading. Mark only the request that starts.
        private readonly List<(VoicePlayRequest Request, ActivityLogRow Row)> _pendingVoiceLogs =
            new List<(VoicePlayRequest, ActivityLogRow)>();

        public event EventHandler HintChanged;

        public event EventHandler<ActivityLogChangedEventArgs> ActivityLogChanged;

        public IReadOnlyList<ActivityLogRow> ActivityLog
        {
            get { return _activityLog; }
        }

        public bool HintVisible { get; private set; }

        public string HintResourceKey { get; private set; }

        public object[] HintFormatArguments { get; private set; }

        public void StartRecognition()
        {
            Tick();
            RecognitionRunning = true;
            WriteOperatorAction(OperatorJob.StartRecognition, null, HintResourceRecognitionRunning);
        }

        public void StopRecognition(bool clearDisplay = false)
        {
            Tick();
            RecognitionRunning = false;
            InvalidateRecognitionWork(clearDisplay);
            WriteOperatorAction(OperatorJob.StopRecognition, null, HintResourceRecognitionStopped);
        }

        // Keep the busy slot owned until its worker completes, but invalidate its result.
        // Releasing it here could let an old completion consume a new worker's slot.
        private void InvalidateRecognitionWork(bool clearDisplay)
        {
            _ocrQueue.Clear();
            InvalidateAutoRegionOcr();
            for (int i = 0; i < _pairs.Count; i++)
            {
                _pairGenerations[i]++;
                if (clearDisplay) ClearPairSubtitleBody(i);
            }
            _darkScreenGeneration++;
            _dialogueOptionsGeneration++;
            SetDialogueHoverPreview(null);
            if (clearDisplay)
            {
                ClearDarkScreen();
                ClearDialogueOptionsRecognition();
                ClearEcho();
            }
            _pendingVoicePlay = null;
            _lastOcrTime = DateTime.MinValue;
        }

        public void NoteAutoRecognitionState(string resourceKey)
        {
            WriteOperatorAction(OperatorJob.AutoRecognition, null, resourceKey);
        }

        public void NoteSubtitleOverflow(int? ordinal)
        {
            WriteOperatorAction(OperatorJob.SubtitleLayout, ordinal, "SubtitleLayout_Overflow");
        }

        public void NoteDwmCaptureFailure(string reason)
        {
            WriteOperatorAction(OperatorJob.Capture, null, "DwmCapture_Failed", reason);
        }

        public void HideSubtitles()
        {
            Tick();
            SubtitlesVisible = false;
            SetDialogueHoverPreview(null);
            WriteOperatorAction(OperatorJob.HideSubtitles, null, HintResourceSubtitlesHidden);
        }

        public void ShowSubtitles()
        {
            Tick();
            SubtitlesVisible = true;
            WriteOperatorAction(OperatorJob.ShowSubtitles, null, HintResourceSubtitlesShown);
        }

        public void CaptureRegionSelected()
        {
            CaptureRegionSelected(0);
        }

        public void CaptureRegionSelected(int pairId)
        {
            Tick();
            int index = IndexOfPair(pairId);
            int? ordinal = index >= 0 ? index + 1 : (int?)null;
            WriteOperatorAction(OperatorJob.BoxCapture, ordinal, HintResourceCaptureRegionBoxed);
        }

        public void CaptureRegionSelectionCancelled()
        {
            Tick();
            WriteOperatorAction(OperatorJob.BoxCapture, null, HintResourceCaptureRegionMissing);
        }

        public void Refresh(bool hasCaptureRegion, bool foundText)
        {
            Tick();
            if (!hasCaptureRegion)
            {
                WriteOperatorAction(OperatorJob.Refresh, null, HintResourceCaptureRegionMissing);
                return;
            }

            if (foundText)
            {
                WriteOperatorAction(OperatorJob.Refresh, null, HintResourceRefreshed);
            }
            else
            {
                WriteOperatorAction(OperatorJob.Refresh, null, HintResourceRefreshFoundNoText);
            }
        }

        public void ChangeVoiceSpeed(double speed)
        {
            Tick();
            string speedText = speed.ToString("0.##", CultureInfo.InvariantCulture);
            WriteOperatorAction(OperatorJob.VoiceSpeed, null, HintResourceVoiceSpeed, speedText);
        }

        public void NoteOcrMiss()
        {
            Tick();
        }

        public void NoteMatchMiss()
        {
            Tick();
        }

        public void NoteVoicePlaybackStarted()
        {
            if (_pendingVoiceLogs.Count != 0) NoteVoicePlaybackStarted(_pendingVoiceLogs[0].Request);
        }

        internal void NoteVoicePlaybackStarted(bool extraPath)
        {
            var pending = _pendingVoiceLogs.Find(item => item.Request.ExtraPath == extraPath);
            if (pending.Request != null) NoteVoicePlaybackStarted(pending.Request);
        }

        internal void NoteVoicePlaybackStarted(VoicePlayRequest request)
        {
            int index = _pendingVoiceLogs.FindIndex(item => item.Request == request);
            if (index < 0) return;
            ActivityLogRow row = _pendingVoiceLogs[index].Row;
            _pendingVoiceLogs.RemoveAt(index);
            if (row.IncludeVoiceJob())
            {
                ActivityLogChanged?.Invoke(
                    this,
                    new ActivityLogChangedEventArgs(null, row, removedCount: 0));
            }
        }

        public void NoteLanguagePackLoadStarted(string language)
        {
            WriteLanguagePackRow(OperatorJob.LanguagePackLoad, ResultResourceLanguagePackStart, language);
        }

        public void NoteLanguagePackLoadFinished(string language, bool succeeded)
        {
            WriteLanguagePackRow(
                OperatorJob.LanguagePackLoad,
                succeeded ? ResultResourceLanguagePackDone : ResultResourceLanguagePackFailed,
                language);
        }

        public void NoteLanguagePackDownloadStarted(string language)
        {
            WriteLanguagePackRow(OperatorJob.LanguagePackDownload, ResultResourceLanguagePackStart, language);
        }

        public void NoteLanguagePackDownloadFinished(string language, bool succeeded)
        {
            WriteLanguagePackRow(
                OperatorJob.LanguagePackDownload,
                succeeded ? ResultResourceLanguagePackDone : ResultResourceLanguagePackFailed,
                language);
        }

        private void ExpireHintIfNeeded()
        {
            if (HintVisible && _hintExpiresAt.HasValue && _utcNow() >= _hintExpiresAt.Value)
            {
                ClearHint();
            }
        }

        private string _sourceLanguage;
        private string _targetLanguages;
        internal Favorites.Dialogue LatestDialogue { get; private set; }

        private Favorites.Dialogue CaptureDialogue(string original, string translation, bool updateLatest)
        {
            var dialogue = Favorites.Dialogue.Capture(AppliedGame, _sourceLanguage, _targetLanguages,
                original, translation, LatestDialogue);
            if (updateLatest && dialogue != null) LatestDialogue = dialogue;
            return dialogue;
        }

        internal void InvalidateLanguagePack()
        {
            // A same-game update leaves the layout and recognition mode in
            // place, but neither displayed lines nor pending matches are valid.
            SetDialogueLanguages(null, null, null);
            InvalidateRecognitionWork(clearDisplay: true);
        }

        internal void SetDialogueLanguages(string input, string output, string second)
        {
            string targets = string.IsNullOrWhiteSpace(second) ? output : output + " + " + second;
            if (_sourceLanguage != input || _targetLanguages != targets)
            {
                LatestDialogue = null;
                _matchCache.Clear();
            }
            _sourceLanguage = input;
            _targetLanguages = targets;
        }

        internal void ShowFavoriteHint(string resourceKey)
        {
            HintResourceKey = resourceKey;
            HintFormatArguments = null;
            HintVisible = true;
            _hintExpiresAt = _utcNow().AddMilliseconds(HintDurationMs);
            HintChanged?.Invoke(this, EventArgs.Empty);
        }

        private void WriteOperatorAction(
            OperatorJob job,
            int? pairOrdinal,
            string resultResourceKey,
            params object[] formatArguments)
        {
            DateTime now = _utcNow();
            object[] args = formatArguments == null || formatArguments.Length == 0
                ? null
                : (object[])formatArguments.Clone();
            HintResourceKey = resultResourceKey;
            HintFormatArguments = args;
            HintVisible = true;
            _hintExpiresAt = now.AddMilliseconds(HintDurationMs);
            HintChanged?.Invoke(this, EventArgs.Empty);

            bool voicePrimary = false;
            if (pairOrdinal.HasValue)
            {
                int index = pairOrdinal.Value - 1;
                if (index >= 0 && index < _pairs.Count)
                {
                    voicePrimary = _pairs[index].Id == VoicePrimaryId;
                }
            }

            AppendActivityLogRow(
                now,
                new[] { job },
                pairOrdinal.HasValue ? ActivityLogScope.Pair : ActivityLogScope.Global,
                pairOrdinal,
                voicePrimary,
                resultResourceKey,
                args,
                null,
                null,
                null,
                false,
                false,
                false);
        }

        private void WritePipelineForSlot(
            int slot,
            bool miss,
            string content,
            string ocrText,
            string original,
            bool matchMiss,
            bool isRepeat)
        {
            ActivityLogScope scope;
            int? pairOrdinal = null;
            bool voicePrimary = false;
            if (slot == DarkScreenOcrSlot)
            {
                scope = ActivityLogScope.DarkScreen;
            }
            else if (slot == DialogueOptionsOcrSlot)
            {
                scope = ActivityLogScope.DialogueOptions;
            }
            else
            {
                scope = ActivityLogScope.Pair;
                pairOrdinal = slot + 1;
                if (slot >= 0 && slot < _pairs.Count)
                {
                    voicePrimary = _pairs[slot].Id == VoicePrimaryId;
                }
            }

            WritePipelineResult(
                scope,
                pairOrdinal,
                voicePrimary,
                miss,
                content,
                ocrText,
                original,
                matchMiss,
                isRepeat);
        }

        private void WritePipelineResult(
            ActivityLogScope scope,
            int? pairOrdinal,
            bool voicePrimary,
            bool miss,
            string content,
            string ocrText,
            string original,
            bool matchMiss,
            bool isRepeat)
        {
            var jobs = new List<OperatorJob> { OperatorJob.Capture, OperatorJob.Ocr };
            string translation = null;
            string resultKey = null;
            bool detectionMiss = miss;
            if (detectionMiss)
            {
                resultKey = ResultResourceDetectionMiss;
                matchMiss = false;
                ocrText = null;
                original = null;
            }
            else
            {
                translation = string.IsNullOrEmpty(content) ? null : content;
                if (matchMiss || !string.IsNullOrEmpty(original) || !string.IsNullOrEmpty(translation))
                {
                    jobs.Add(OperatorJob.Match);
                }
                else
                {
                    matchMiss = false;
                }
            }

            AppendActivityLogRow(
                _utcNow(),
                jobs,
                scope,
                pairOrdinal,
                voicePrimary,
                resultKey,
                null,
                ocrText,
                original,
                translation,
                detectionMiss,
                matchMiss,
                isRepeat);
        }

        private void WriteDialogueChoiceRow(string echo, string original, string translation)
        {
            // Legacy ExtraPathSample choices only carry the display text. Matched
            // choices keep the source and translation separate from the display marker.
            bool matched = !string.IsNullOrWhiteSpace(original);
            AppendActivityLogRow(
                _utcNow(),
                new[] { OperatorJob.Match },
                ActivityLogScope.DialogueOptions,
                null,
                false,
                null,
                null,
                matched ? null : echo,
                matched ? original : null,
                matched ? translation : null,
                false,
                false,
                false);
        }

        private void WriteLanguagePackRow(OperatorJob job, string resultResourceKey, string language)
        {
            AppendActivityLogRow(
                _utcNow(),
                new[] { job },
                ActivityLogScope.Global,
                null,
                false,
                resultResourceKey,
                new object[] { language ?? string.Empty },
                null,
                null,
                null,
                false,
                false,
                false);
        }

        private void AppendActivityLogRow(
            DateTime utcTimestamp,
            IReadOnlyList<OperatorJob> jobs,
            ActivityLogScope scope,
            int? pairOrdinal,
            bool voicePrimary,
            string resultResourceKey,
            object[] resultFormatArguments,
            string ocrText,
            string original,
            string translation,
            bool detectionMiss,
            bool matchMiss,
            bool isRepeat)
        {
            var row = new ActivityLogRow(
                utcTimestamp,
                jobs,
                scope,
                pairOrdinal,
                voicePrimary,
                resultResourceKey,
                resultFormatArguments,
                ocrText,
                original,
                translation,
                detectionMiss,
                matchMiss,
                isRepeat);
            // Capture the context at recognition time, before game or language switches.
            if (!detectionMiss && !matchMiss)
            {
                // A newly hovered choice can finish OCR while the previous confirmation
                // is still shown. Keep it available in the log until its preview takes over.
                bool hiddenPreview = scope == ActivityLogScope.DialogueOptions &&
                    row.Job == OperatorJob.Capture && _echoContent.Length != 0;
                row.FavoriteText = CaptureDialogue(original, translation, updateLatest: !hiddenPreview);
            }
            _activityLog.Add(row);

            int removedCount = _activityLog.Count - MaxActivityLogRows;
            if (removedCount > 0)
            {
                for (int i = 0; i < removedCount && _pendingVoiceLogs.Count != 0; i++)
                    _pendingVoiceLogs.RemoveAll(item => item.Row == _activityLog[i]);
                _activityLog.RemoveRange(0, removedCount);
            }

            ActivityLogChanged?.Invoke(
                this,
                new ActivityLogChangedEventArgs(row, null, removedCount));
        }

        private void RememberVoiceLogRow(VoicePlayRequest request)
        {
            // A new primary line supersedes any extra speech that has not started.
            if (!request.ExtraPath) ClearPendingVoiceLog();
            if (_activityLog.Count != 0)
                _pendingVoiceLogs.Add((request, _activityLog[_activityLog.Count - 1]));
        }

        private void ClearPendingVoiceLog() => _pendingVoiceLogs.Clear();

        private void ClearHint()
        {
            HintVisible = false;
            HintResourceKey = null;
            HintFormatArguments = null;
            _hintExpiresAt = null;
            HintChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
