using System.IO;
using GI_Subtitles.Core.Config;
using GI_Subtitles.Services.OCR;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using OpenCvSharp;

namespace GI_Test
{
    [TestClass]
    public class TestDialogueChoicePatterns
    {
        private static readonly Point Pointer = new Point(330, 710);
        private static readonly Size Screen = new Size(1920, 1080);

        private static Mat Scene(bool row = true, bool sibling = false)
        {
            var frame = new Mat(Screen, MatType.CV_8UC3, Scalar.All(120));
            // A short, ambiguous label still needs siblings or a learned layout for hover.
            if (row) TestPlainChoiceLocator.Draw(frame, new Rect(100, 680, 560, 64), "OK", true);
            if (sibling) TestPlainChoiceLocator.Draw(frame, new Rect(100, 760, 560, 64), "Stay here", false);
            return frame;
        }

        private static void Select(DialogueChoicePatterns patterns, bool translated, bool sibling, bool readable = true)
        {
            using (var tracker = new DialogueChoiceTracker { Patterns = patterns })
            {
                tracker.Observe(Scene(true, sibling), 100, new Point(5, 5));
                tracker.Press(Pointer, 120);
                tracker.Release(Pointer, 135);
                var target = tracker.Current(Pointer, 140);
                Assert.IsNotNull(target);
                target.Readable = readable;
                target.Translation = translated ? "private translated text" : null;
                target.VoiceKey = "private key";
                tracker.Observe(Scene(false), 165, Pointer);
                tracker.LearnConfirmed();
                Assert.IsFalse(tracker.Confirmed);
                tracker.Observe(Scene(false), 260, Pointer);
                Assert.IsTrue(tracker.Confirmed);
                tracker.LearnConfirmed();
                tracker.LearnConfirmed();
            }
        }

        [TestMethod]
        public void RepeatedConfirmedLeftSideButtonsEnableSingleRowHoverButNeverTriggerOnEmptyPixels()
        {
            var map = new Map();
            var patterns = new DialogueChoicePatterns(map, "Zenless");
            using (var tracker = new DialogueChoiceTracker { Patterns = patterns })
            {
                tracker.Observe(Scene(), 100, Pointer);
                Assert.IsNull(tracker.Current(Pointer, 280));
                Select(patterns, true, false);
                Assert.AreEqual(1, map.Writes);
                Assert.IsFalse(patterns.Contains(Screen, Pointer));
                Select(patterns, true, false);
                Assert.AreEqual(2, map.Writes);
                tracker.Patterns = new DialogueChoicePatterns(map, "Zenless");
                Assert.IsTrue(tracker.Patterns.Contains(new Size(3840, 2160), new Point(660, 1420)));
                tracker.Observe(Scene(false), 400, Pointer);
                Assert.IsNull(tracker.Current(Pointer, 600));
                tracker.Observe(Scene(), 700, Pointer);
                Assert.IsNotNull(tracker.Current(Pointer, 900));
                Assert.IsFalse(tracker.Confirmed);
                Assert.IsFalse(map.Data.ToString().Contains("private"));
            }
        }

        [TestMethod]
        public void NoTranslationRequiresReadableSiblingsAndAConfirmedClick()
        {
            var map = new Map();
            var patterns = new DialogueChoicePatterns(map, "Zenless");
            Select(patterns, false, false);
            Select(patterns, false, true, false);
            Assert.AreEqual(0, map.Writes);
            using (var tracker = new DialogueChoiceTracker { Patterns = patterns })
            {
                tracker.Observe(Scene(true, true), 90, Pointer);
                var target = tracker.Current(Pointer, 270);
                Assert.IsNotNull(target);
                target.Readable = true;
                tracker.LearnConfirmed();
                tracker.Press(Pointer, 280);
                tracker.Release(new Point(5, 5), 290);
                tracker.Observe(Scene(false), 350, Pointer);
                tracker.Observe(Scene(false), 430, Pointer);
                tracker.LearnConfirmed();
                Assert.AreEqual(0, map.Writes);
            }
            Select(patterns, false, true);
            Select(patterns, false, true);
            Assert.IsTrue(patterns.Contains(Screen, Pointer));
        }

        [TestMethod]
        public void LearningFromTheCroppedFrameKeepsFullClientCoordinatesAcrossUpgrades()
        {
            var map = new Map();
            var area = new DialogueChoiceArea(new System.Drawing.Rectangle(-3840, -100, 3840, 2160));

            var full = new DialogueChoicePatterns(map, "Game");
            var button = new Rect(1200, 540, 560, 64);
            var text = new Rect(1250, 544, 485, 55);
            var origin = area.ToClient(new Rect());
            var localButton = new Rect(button.X - origin.X, button.Y - origin.Y, button.Width, button.Height);
            var localText = new Rect(text.X - origin.X, text.Y - origin.Y, text.Width, text.Height);
            for (int i = 0; i < 2; i++) full.Record(Screen, button, text);
            var cropped = new DialogueChoicePatterns(map, "Game", area);
            Assert.IsTrue(cropped.Matches(area.FrameSize, localButton, localText));
            cropped.Record(area.FrameSize, localButton, localText);
            Assert.AreEqual(1, ((JArray)map.Data["DialogueChoicePatternsV1.Game"]).Count);
            var reloaded = new DialogueChoicePatterns(map, "Game");
            Assert.IsTrue(reloaded.Contains(Screen, new Point(1480, 570)));
            Assert.IsTrue(reloaded.Matches(Screen, button, text));
        }

        [TestMethod]
        public void PatternsAreIsolatedAndClearedForOneGameOnly()
        {
            var map = new Map();
            foreach (string game in new[] { "Genshin", "Zenless" })
            {
                var profile = new DialogueChoicePatterns(map, game);
                Assert.IsFalse(profile.Contains(Screen, Pointer));
                for (int i = 0; i < 2; i++)
                    profile.Record(Screen, new Rect(100, 680, 560, 64), new Rect(150, 684, 485, 55));
                Assert.IsTrue(profile.Matches(new Size(960, 540), new Rect(50, 340, 280, 32), new Rect(75, 342, 242, 27)));
                Assert.IsFalse(profile.Matches(Screen, new Rect(100, 760, 560, 64), new Rect(150, 764, 485, 55)));
            }
            DialogueChoicePatterns.Forget(map, "Zenless");
            Assert.IsFalse(new DialogueChoicePatterns(map, "Zenless").Contains(Screen, Pointer));
            Assert.IsTrue(new DialogueChoicePatterns(map, "Genshin").Contains(Screen, Pointer));
        }

        [TestMethod]
        public void MalformedLearningDataIsReportedAndCanBeReset()
        {
            var map = new Map();
            map.Data["DialogueChoicePatternsV1.Zenless"] = JArray.Parse("[{Count:2,Height:-1}]");
            Assert.Throws<InvalidDataException>(() => new DialogueChoicePatterns(map, "Zenless"));
            DialogueChoicePatterns.Forget(map, "Zenless");
            Assert.IsFalse(new DialogueChoicePatterns(map, "Zenless").Contains(Screen, Pointer));
        }

        [TestMethod]
        public void NumberBadgeSelectsTheAdjacentBarButStaysOutOfOcr()
        {
            using (var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(140)))
            {
                TestDialogueButtonLocator.DrawChoice(frame, 365, 360, 30, false);
                var badge = new Point(305, 360);
                Cv2.Circle(frame, badge, 16, Scalar.Black, -1);
                Cv2.PutText(frame, "1", new Point(300, 366), HersheyFonts.HersheySimplex, 0.55, Scalar.White, 2);
                Assert.IsTrue(DialogueButtonLocator.TryLocate(frame, badge, out var button, out var text));
                Assert.IsTrue(button.Contains(badge));
                Assert.IsTrue(text.Left > 380 && text.Left < 395);
                Assert.IsFalse(DialogueButtonLocator.TryLocate(frame, new Point(275, 360), out _, out _));
            }
        }

        private sealed class Map : IConfigMap
        {
            public int Writes;
            public readonly JObject Data = new JObject();
            public bool Contains(string key) => Data[key] != null;
            public T Get<T>(string key, T defaultValue) => Contains(key) ? Data[key].ToObject<T>() : defaultValue;
            public void Set<T>(string key, T value) { Data[key] = JToken.FromObject(value); Writes++; }
            public void Remove(string key) => Data.Remove(key);
        }
    }
}
