using System;
using System.Linq;
using GI_Subtitles.Core.Overlay;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestDialogueHoverPreview
    {
        private DateTime _now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

        private LiveOverlaySession StartSession()
        {
            var session = new LiveOverlaySession(new IntervalStore(), null, () => _now, "Genshin");
            session.SetCapture(0, new OverlayRect(10, 80, 200, 30));
            session.SetDisplay(0, new OverlayRect(20, 40, 250, 35));
            session.SetDialogueOptionScan(true);
            session.StartRecognition();
            return session;
        }

        [TestMethod]
        public void HoverShowsTranslationWithoutVoiceOrChoiceLog()
        {
            var session = StartSession();
            int rows = session.ActivityLog.Count;
            Assert.IsTrue(session.SetDialogueHoverPreview("First"));
            Assert.IsFalse(session.SetDialogueHoverPreview("First"));
            Assert.IsTrue(session.DialogueChoiceEcho.Visible);
            Assert.IsTrue(session.DialogueChoiceEcho.FollowsVoicePrimary);
            Assert.AreEqual(20, session.DialogueChoiceEcho.Display.X);
            Assert.AreEqual("◆ First", session.DialogueChoiceEcho.Content);

            session.SetDialogueOptionDisplay(new OverlayRect(51, 20, 240, 30));
            Assert.IsTrue(session.SetDialogueHoverPreview("◆ Second"));
            _now = _now.AddSeconds(5);
            session.Tick();
            Assert.IsFalse(session.DialogueChoiceEcho.FollowsVoicePrimary);
            Assert.AreEqual(51, session.DialogueChoiceEcho.Display.X);
            Assert.AreEqual("◆ Second", session.DialogueChoiceEcho.Content);
            Assert.IsTrue(session.SetDialogueHoverPreview(null));
            Assert.IsFalse(session.DialogueChoiceEcho.Visible);
            Assert.IsNull(session.TakeVoicePlayRequest());
            Assert.IsFalse(session.VoicePlaybackActive);
            Assert.AreEqual(rows, session.ActivityLog.Count);
        }

        [TestMethod]
        public void ConfirmationSupersedesHoverAndSurvivesPointerExitForThreeSeconds()
        {
            var session = StartSession();
            int rows = session.ActivityLog.Count;
            session.SetDialogueHoverPreview("First");
            Assert.IsTrue(session.ConfirmDialogueButton("Second", requestVoice: true));
            Assert.AreEqual(rows + 1, session.ActivityLog.Count);
            Assert.AreEqual("◆ Second", session.ActivityLog[rows].OcrText);
            var request = session.TakeVoicePlayRequest();
            Assert.IsNotNull(request);
            Assert.IsTrue(request.ExtraPath);
            Assert.AreEqual("◆ Second", request.Content);

            session.SetDialogueHoverPreview("Next");
            Assert.AreEqual("◆ Second", session.DialogueChoiceEcho.Content);
            session.CancelDialogueButton();
            _now = _now.AddMilliseconds(LiveOverlaySession.DialogueChoiceEchoDurationMs - 1);
            session.Tick();
            Assert.IsTrue(session.DialogueChoiceEcho.Visible);
            _now = _now.AddMilliseconds(1);
            session.Tick();
            Assert.IsFalse(session.DialogueChoiceEcho.Visible);
            Assert.IsNull(session.TakeVoicePlayRequest());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ConfirmingCachedChoiceUsesItsOwnMatchForHotkeyAndLog(bool requestVoice)
        {
            var session = StartSession();
            session.SetDialogueLanguages("CHS", "EN", "JP");
            const string first = "Go\n行く";
            session.QueueDialogueButtonOcr();
            session.CompleteOcr(false, content: first, ocrText: "走巴", original: "走吧");
            session.SetDialogueHoverPreview(first, "走吧");
            session.QueueDialogueButtonOcr();
            session.CompleteOcr(false, content: "Wait", ocrText: "等等", original: "等等");
            session.SetDialogueHoverPreview("Wait", "等等");
            var other = session.ActivityLog.Last();
            Assert.AreEqual("等等", session.LatestDialogue.Original);

            // Clicking the first button again can bypass both hover dwell and OCR.
            int rows = session.ActivityLog.Count;
            Assert.AreEqual(requestVoice, session.ConfirmDialogueButton(first, requestVoice, original: "走吧"));
            Assert.AreEqual(rows + 1, session.ActivityLog.Count);
            var confirmed = session.ActivityLog.Last();
            Assert.AreEqual(ActivityLogScope.DialogueOptions, confirmed.Scope);
            CollectionAssert.AreEqual(new[] { OperatorJob.Match }, confirmed.Jobs.ToArray());
            Assert.IsNull(confirmed.OcrText);
            Assert.AreEqual("走吧", confirmed.Original);
            Assert.AreEqual(first, confirmed.Translation);
            Assert.AreSame(confirmed.FavoriteText, session.LatestDialogue);
            Assert.AreEqual("走吧", session.LatestDialogue.Original);
            Assert.AreEqual(first, session.LatestDialogue.Translation);
            Assert.AreEqual("EN + JP", session.LatestDialogue.Target);
            Assert.AreEqual("等等", other.FavoriteText.Original);
            Assert.AreEqual("◆ " + first, session.DialogueChoiceEcho.Content);
            Assert.AreEqual(requestVoice, session.TakeVoicePlayRequest() != null);
        }

        [TestMethod]
        public void CachedHoverRefreshesFavoriteWithoutRedrawingIdenticalTranslationsOrLogging()
        {
            var session = StartSession();
            session.SetDialogueLanguages("CHS", "EN", "");
            int rows = session.ActivityLog.Count;
            Assert.IsTrue(session.SetDialogueHoverPreview("Yes", "好"));
            Assert.IsFalse(session.SetDialogueHoverPreview("Yes", "好的"));
            Assert.AreEqual("好的", session.LatestDialogue.Original);
            Assert.IsFalse(session.SetDialogueHoverPreview("Yes", "好"));
            Assert.AreEqual("好", session.LatestDialogue.Original);
            Assert.AreEqual(rows, session.ActivityLog.Count);
            Assert.IsNull(session.TakeVoicePlayRequest());

            session.ApplyPairResult(0, false, "New", "", "新台词", "新台词", false, force: true);
            Assert.IsFalse(session.SetDialogueHoverPreview("Yes", "好"));
            Assert.AreEqual("新台词", session.LatestDialogue.Original);
        }

        [TestMethod]
        public void HoverBehindConfirmationIsAvailableInLogBeforeItBecomesTheActiveFavorite()
        {
            var session = StartSession();
            session.SetDialogueLanguages("CHS", "EN", "");
            session.ConfirmDialogueButton("Go", requestVoice: false, original: "走吧");
            session.QueueDialogueButtonOcr();
            session.CompleteOcr(false, content: "Wait", ocrText: "等等", original: "等等");
            session.SetDialogueHoverPreview("Wait", "等等");
            Assert.AreEqual("等等", session.ActivityLog.Last().FavoriteText.Original);
            Assert.AreEqual("◆ Go", session.DialogueChoiceEcho.Content);
            Assert.AreEqual("走吧", session.LatestDialogue.Original);

            _now = _now.AddMilliseconds(LiveOverlaySession.DialogueChoiceEchoDurationMs);
            session.Tick();
            session.SetDialogueHoverPreview("Wait", "等等");
            Assert.AreEqual("◆ Wait", session.DialogueChoiceEcho.Content);
            Assert.AreEqual("等等", session.LatestDialogue.Original);
        }

        [TestMethod]
        public void FastClickCanReplaceBusyHoverWithoutTakingItsSlot()
        {
            var session = StartSession();
            session.QueueDialogueButtonOcr();
            int? stale = session.BusyOcrGeneration;
            Assert.AreEqual(LiveOverlaySession.DialogueOptionsOcrSlot, session.BusyOcrSlot);
            int rows = session.ActivityLog.Count;
            session.CancelDialogueButton();
            session.QueueDialogueButtonOcr();
            session.QueueDialogueButtonOcr();
            Assert.AreEqual(stale, session.BusyOcrGeneration);
            Assert.IsFalse(session.IsOcrWorkCurrent(session.BusyOcrSlot, stale));
            Assert.AreEqual(1, session.OcrQueue.Count);

            _now = _now.AddSeconds(1);
            session.CompleteOcr(false, ocrText: "Old");
            Assert.AreEqual(rows, session.ActivityLog.Count);
            Assert.AreEqual(LiveOverlaySession.DialogueOptionsOcrSlot, session.BusyOcrSlot);
            Assert.AreNotEqual(stale, session.BusyOcrGeneration);
            session.CompleteOcr(false, ocrText: "New");
            Assert.IsNull(session.TakeVoicePlayRequest());
            Assert.IsTrue(session.ConfirmDialogueButton("New translation", requestVoice: true));
            Assert.AreEqual("◆ New translation", session.TakeVoicePlayRequest().Content);
        }

        [TestMethod]
        public void ClickQueuesVoiceBehindActiveSubtitleAndMarksEachPlaybackSeparately()
        {
            var session = StartSession();
            int primary = session.ActivityLog.Count;
            session.Beat(PairFrameSample.ChangedAndStable());
            session.CompleteOcr(false, content: "Subtitle", ocrText: "Subtitle");
            Assert.IsFalse(session.TakeVoicePlayRequest().ExtraPath);
            int choice = session.ActivityLog.Count;
            Assert.IsTrue(session.ConfirmDialogueButton("Choice", requestVoice: true));
            Assert.IsTrue(session.TakeVoicePlayRequest().ExtraPath);

            session.NoteVoicePlaybackStarted(extraPath: false);
            Assert.IsTrue(session.ActivityLog[primary].Jobs.Contains(OperatorJob.Voice));
            Assert.IsFalse(session.ActivityLog[choice].Jobs.Contains(OperatorJob.Voice));
            session.NoteVoicePlaybackStarted(extraPath: true);
            Assert.IsTrue(session.ActivityLog[choice].Jobs.Contains(OperatorJob.Voice));
            Assert.IsTrue(session.VoicePlaybackActive);
        }

        [TestMethod]
        [DataRow("甲", "Okay.")]
        [DataRow("乙", "Right.")]
        [DataRow("乙", "Okay.")]
        public void NewLineWithSameTranslationSupersedesChoiceAndNoisyRepeatStaysSilent(
            string speaker, string source)
        {
            var session = StartSession();
            session.SetDialogueLanguages("EN", "CHS", "");
            session.Beat(PairFrameSample.ChangedAndStable());
            session.CompleteOcr(false, "好", "甲", "Right.", "Right.");
            Assert.IsFalse(session.TakeVoicePlayRequest().ExtraPath);
            int choice = session.ActivityLog.Count;
            Assert.IsTrue(session.ConfirmDialogueButton("Choice", requestVoice: true));
            Assert.IsTrue(session.TakeVoicePlayRequest().ExtraPath);

            _now = _now.AddMilliseconds(session.EngineOcrIntervalMs);
            session.Beat(PairFrameSample.ChangedAndStable());
            session.CompleteOcr(false, "好", speaker, source, source);
            var next = session.TakeVoicePlayRequest();
            Assert.IsNotNull(next);
            Assert.IsFalse(next.ExtraPath);
            Assert.AreEqual(speaker, next.Header);
            Assert.IsFalse(session.ActivityLog.Last().IsRepeat);
            Assert.AreEqual(source, session.LatestDialogue.Original);
            session.NoteVoicePlaybackStarted(extraPath: true);
            Assert.IsFalse(session.ActivityLog[choice].Jobs.Contains(OperatorJob.Voice));

            // A transient miss keeps the displayed line. Recovery must not interrupt
            // speech again merely because the raw OCR text changed.
            session.ApplyPairResult(0, false, ocrText: "partial", matchMiss: true);
            session.ApplyPairResult(0, false, "好", speaker, "noisy", source);
            Assert.IsNull(session.TakeVoicePlayRequest());
            session.Beat(PairFrameSample.StableNoText());
            session.ApplyPairResult(0, false, "好", speaker, source, source);
            Assert.IsNotNull(session.TakeVoicePlayRequest());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ConsecutiveChoicesMarkOnlyTheRequestThatActuallyStarted(bool firstSucceeded)
        {
            var session = StartSession();
            var queue = new MainWindow.SubtitleAudioQueue();
            MainWindow.VoiceAudioSource Confirm(string content)
            {
                Assert.IsTrue(session.ConfirmDialogueButton(content, requestVoice: true));
                return new MainWindow.VoiceAudioSource
                {
                    RequestLabel = "dialogue-option", LogRequest = session.TakeVoicePlayRequest()
                };
            }

            Assert.IsTrue(queue.Schedule(Confirm("First")));
            var first = queue.Take();
            var firstRow = session.ActivityLog.Last();
            // The next two clicks happen before the first download finishes.
            Assert.IsFalse(queue.Schedule(Confirm("Replaced")));
            var skippedRow = session.ActivityLog.Last();
            Assert.IsFalse(queue.Schedule(Confirm("Last")));
            var lastRow = session.ActivityLog.Last();
            if (firstSucceeded)
            {
                session.NoteVoicePlaybackStarted(first.LogRequest);
                session.NoteVoicePlaybackStarted(first.LogRequest); // normal-speed retry
            }
            Assert.AreEqual(firstSucceeded, firstRow.Jobs.Contains(OperatorJob.Voice));
            Assert.IsFalse(skippedRow.Jobs.Contains(OperatorJob.Voice));
            Assert.IsFalse(lastRow.Jobs.Contains(OperatorJob.Voice));

            var last = queue.Take();
            session.NoteVoicePlaybackStarted(last.LogRequest);
            Assert.AreEqual(firstSucceeded, firstRow.Jobs.Contains(OperatorJob.Voice));
            Assert.IsFalse(skippedRow.Jobs.Contains(OperatorJob.Voice));
            Assert.IsTrue(lastRow.Jobs.Contains(OperatorJob.Voice));
        }

        [TestMethod]
        public void NewSubtitleCancelsPendingChoiceVoiceLogWithoutHidingItsTranslation()
        {
            var session = StartSession();
            int choice = session.ActivityLog.Count;
            Assert.IsTrue(session.ConfirmDialogueButton("Choice", requestVoice: true));
            var cancelled = session.TakeVoicePlayRequest();
            Assert.IsTrue(cancelled.ExtraPath);
            int subtitle = session.ActivityLog.Count;
            session.Beat(PairFrameSample.ChangedAndStable());
            session.CompleteOcr(false, content: "New line", ocrText: "New line");
            Assert.IsFalse(session.TakeVoicePlayRequest().ExtraPath);
            session.NoteVoicePlaybackStarted(cancelled);
            session.NoteVoicePlaybackStarted(extraPath: true);
            session.NoteVoicePlaybackStarted(extraPath: false);
            Assert.IsFalse(session.ActivityLog[choice].Jobs.Contains(OperatorJob.Voice));
            Assert.IsTrue(session.ActivityLog[subtitle].Jobs.Contains(OperatorJob.Voice));
            Assert.AreEqual("◆ Choice", session.DialogueChoiceEcho.Content);
        }

        [TestMethod]
        public void SilentChoiceDoesNotEndActiveVoiceOrConsumeExistingRequest()
        {
            var session = StartSession();
            session.Beat(PairFrameSample.ChangedAndStable());
            session.CompleteOcr(false, content: "Subtitle");
            int token = session.VoicePlaybackToken;
            Assert.IsFalse(session.ConfirmDialogueButton("Early click", requestVoice: true));
            Assert.AreEqual("Subtitle", session.TakeVoicePlayRequest().Content);
            Assert.IsFalse(session.ConfirmDialogueButton("Muted or unmatched", requestVoice: false));
            Assert.AreEqual("◆ Muted or unmatched", session.DialogueChoiceEcho.Content);
            Assert.IsTrue(session.VoicePlaybackActive);
            Assert.AreEqual(token, session.VoicePlaybackToken);
            Assert.IsNull(session.TakeVoicePlayRequest());
        }

        [TestMethod]
        public void CancellingQueuedHoverPreservesOrdinarySubtitleWork()
        {
            var session = StartSession();
            session.Beat(PairFrameSample.ChangedAndStable());
            session.QueueDialogueButtonOcr();
            Assert.AreEqual(1, session.OcrQueue.Count);
            session.CancelDialogueButton();
            Assert.AreEqual(0, session.OcrQueue.Count);
            Assert.AreEqual(0, session.BusyOcrSlot);
            session.CompleteOcr(false, content: "Subtitle");
            Assert.AreEqual("Subtitle", session.PairBodies[0].Content);
        }

        [TestMethod]
        public void HoverClearsOnCloseHidePauseDisableCaptureLossAndGameChange()
        {
            var session = StartSession();
            session.SetDialogueHoverPreview("A");
            session.Beat(ExtraPathSample.DialogueOptionsEnded());
            Assert.IsFalse(session.DialogueChoiceEcho.Visible);
            session.SetDialogueHoverPreview("B");
            session.HideSubtitles();
            session.ShowSubtitles();
            Assert.IsFalse(session.DialogueChoiceEcho.Visible);
            session.SetDialogueHoverPreview("C");
            session.StopRecognition();
            AssertInactive(session);
            session.StartRecognition();
            Assert.IsFalse(session.DialogueChoiceEcho.Visible);
            session.SetDialogueHoverPreview("D");
            session.SetDialogueOptionScan(false);
            AssertInactive(session);
            session.SetDialogueOptionScan(true);
            session.SetDialogueHoverPreview("E");
            session.ClearCapture(0);
            AssertInactive(session);
            session.SetCapture(0, new OverlayRect(10, 80, 200, 30));
            session.SetDialogueHoverPreview("F");
            session.ApplyGame("StarRail");
            session.SetCapture(0, new OverlayRect(10, 80, 200, 30));
            session.SetDisplay(0, new OverlayRect(20, 40, 250, 35));
            AssertInactive(session);
        }

        private static void AssertInactive(LiveOverlaySession session)
        {
            int rows = session.ActivityLog.Count;
            session.QueueDialogueButtonOcr();
            Assert.IsFalse(session.SetDialogueHoverPreview("Late result"));
            Assert.IsFalse(session.ConfirmDialogueButton("Late result", requestVoice: true));
            Assert.IsNull(session.BusyOcrSlot);
            Assert.IsFalse(session.DialogueChoiceEcho.Visible);
            Assert.IsNull(session.TakeVoicePlayRequest());
            Assert.AreEqual(rows, session.ActivityLog.Count);
        }

        private sealed class IntervalStore : IOcrIntervalStore
        {
            public int Read(int defaultValue) => defaultValue;
            public void Write(int milliseconds) { }
        }
    }
}
