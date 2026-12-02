namespace GI_Subtitles.Core.Overlay
{
    public enum GamePresence { Closed, Starting, Minimized, Background, Foreground }
    public enum AutoRecognitionState { Disabled, Waiting, Starting, Minimized, Background, Running, UserPaused, NotReady, DetectionFailed }

    /// <summary>UI-thread policy only; window discovery and OCR remain owned by their adapters.</summary>
    public sealed class GameAutoRecognition
    {
        public bool UserPaused { get; private set; }
        public AutoRecognitionState State { get; private set; }

        public void SetUserPaused(bool paused) { UserPaused = paused; }

        public AutoRecognitionState Evaluate(bool enabled, GamePresence presence, bool ready, bool detectionFailed)
        {
            State = !enabled ? AutoRecognitionState.Disabled
                : UserPaused ? AutoRecognitionState.UserPaused
                : detectionFailed ? AutoRecognitionState.DetectionFailed
                : presence == GamePresence.Closed ? AutoRecognitionState.Waiting
                : presence == GamePresence.Starting ? AutoRecognitionState.Starting
                : presence == GamePresence.Minimized ? AutoRecognitionState.Minimized
                : presence == GamePresence.Background ? AutoRecognitionState.Background
                : !ready ? AutoRecognitionState.NotReady
                : AutoRecognitionState.Running;
            return State;
        }
    }
}
