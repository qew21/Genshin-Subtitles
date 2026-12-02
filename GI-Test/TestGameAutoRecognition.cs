using GI_Subtitles.Core.Overlay;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestGameAutoRecognition
    {
        [TestMethod]
        public void GameLifecycle_OnlyForegroundReadyRuns_ThenWaitsForRelaunch()
        {
            var policy = new GameAutoRecognition();
            Assert.AreEqual(AutoRecognitionState.Waiting, policy.Evaluate(true, GamePresence.Closed, true, false));
            Assert.AreEqual(AutoRecognitionState.Starting, policy.Evaluate(true, GamePresence.Starting, true, false));
            Assert.AreEqual(AutoRecognitionState.NotReady, policy.Evaluate(true, GamePresence.Foreground, false, false));
            Assert.AreEqual(AutoRecognitionState.Running, policy.Evaluate(true, GamePresence.Foreground, true, false));
            Assert.AreEqual(AutoRecognitionState.Background, policy.Evaluate(true, GamePresence.Background, true, false));
            Assert.AreEqual(AutoRecognitionState.Minimized, policy.Evaluate(true, GamePresence.Minimized, true, false));
            Assert.AreEqual(AutoRecognitionState.Running, policy.Evaluate(true, GamePresence.Foreground, true, false));
            Assert.AreEqual(AutoRecognitionState.Waiting, policy.Evaluate(true, GamePresence.Closed, true, false));
        }

        [TestMethod]
        public void ManualPause_SurvivesAltTabAndGameRestart_UntilExplicitResume()
        {
            var policy = new GameAutoRecognition();
            policy.SetUserPaused(true);
            foreach (GamePresence presence in new[] { GamePresence.Background, GamePresence.Closed, GamePresence.Foreground })
                Assert.AreEqual(AutoRecognitionState.UserPaused, policy.Evaluate(true, presence, true, false));
            policy.SetUserPaused(false);
            Assert.AreEqual(AutoRecognitionState.Running, policy.Evaluate(true, GamePresence.Foreground, true, false));
        }

        [TestMethod]
        public void DetectionFailure_DoesNotAuthorizeCapture_AndCanRecover()
        {
            var policy = new GameAutoRecognition();
            Assert.AreEqual(AutoRecognitionState.DetectionFailed, policy.Evaluate(true, GamePresence.Foreground, true, true));
            Assert.AreEqual(AutoRecognitionState.Running, policy.Evaluate(true, GamePresence.Foreground, true, false));
            Assert.AreEqual(AutoRecognitionState.Disabled, policy.Evaluate(false, GamePresence.Foreground, true, false));
        }
    }
}
