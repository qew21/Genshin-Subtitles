using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GI_Subtitles.Common;
using GI_Subtitles.Services.Translation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace GI_Test
{
    [TestClass]
    public class TestOptimizedMatcherCache
    {
        [TestMethod]
        public void ColdBuild_ReusesEqualTextWithoutChangingTranslations()
        {
            string key = new string("你好世界".ToCharArray());
            string value = new string(key.ToCharArray());
            var content = new Dictionary<string, string> { { key, value } };
            var matcher = new OptimizedMatcher(content, "CHS");
            var entry = matcher.Entries[0];

            Assert.AreSame(entry.OriginalKey, entry.NormalizedKey);
            Assert.AreSame(entry.OriginalKey, entry.Value);
            Assert.AreSame(entry.Value, content[key]);
            AssertMatch(matcher, key, key, value);

            var translated = new OptimizedMatcher(
                new Dictionary<string, string> { { "Hello, World!", "你好世界" } }, "EN");
            Assert.AreEqual("helloworld", translated.Entries[0].NormalizedKey);
            AssertMatch(translated, "Hello World", "Hello, World!", "你好世界");
        }

        [TestMethod]
        public void CachedMatcher_ReusesEqualTextAndPreservesSerializedBytes()
        {
            WithTempDirectory(directory =>
            {
                const string fingerprint = "unchanged-content";
                string cachePath = Path.Combine(directory, "matcher.bin");
                string restoredPath = Path.Combine(directory, "restored.bin");
                var original = new OptimizedMatcher(
                    new Dictionary<string, string> {
                        { "你好世界", "你好世界" },
                        { "Hello, World!", "helloworld" }
                    }, "EN");
                OptimizedMatcherCache.Save(cachePath, fingerprint, original);

                Assert.IsTrue(OptimizedMatcherCache.TryLoad(cachePath, fingerprint, out OptimizedMatcher restored));
                var chinese = Array.Find(restored.Entries, entry => entry.OriginalKey == "你好世界");
                var english = Array.Find(restored.Entries, entry => entry.OriginalKey == "Hello, World!");
                Assert.AreSame(chinese.OriginalKey, chinese.Value);
                Assert.AreSame(english.NormalizedKey, english.Value);
                OptimizedMatcherCache.Save(restoredPath, fingerprint, restored);
                CollectionAssert.AreEqual(File.ReadAllBytes(cachePath), File.ReadAllBytes(restoredPath));
                AssertMatchEqual(original, restored, "Hello World");
            });
        }

        [TestMethod]
        public void SavedMatcher_PreservesMatchResultsAndPostingOrder()
        {
            WithTempDirectory(directory =>
            {
                string contentPath = Path.Combine(directory, "content.json");
                File.WriteAllText(contentPath, "{\"你好世界\":\"hello\",\"你好旅行者\":\"hello traveler\",\"世界任务\":\"world quest\"}");
                var content = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(contentPath));
                var original = new OptimizedMatcher(content, "CHS");
                string fingerprint = OptimizedMatcherCache.CreateFingerprint(contentPath, "CHS");
                string cachePath = OptimizedMatcherCache.GetCachePath(contentPath);

                OptimizedMatcherCache.Save(cachePath, fingerprint, original);

                Assert.IsTrue(OptimizedMatcherCache.TryLoad(cachePath, fingerprint, out OptimizedMatcher restored));
                AssertMatchEqual(original, restored, "你好世界");
                AssertMatchEqual(original, restored, "你好旅行");
                AssertMatchEqual(original, restored, "世界任");
                Assert.IsFalse(OptimizedMatcherCache.TryLoad(cachePath, "wrong-fingerprint", out _));
            });
        }

        [TestMethod]
        public void PreallocatedCache_DoesNotPublishShortOrInterruptedWrites()
        {
            WithTempDirectory(directory =>
            {
                string path = Path.Combine(directory, "map.json");
                File.WriteAllText(path, "old");
                Assert.ThrowsExactly<InvalidDataException>(() =>
                    GeneratedCacheFile.Write(path, 4096, stream => stream.WriteByte(42)));
                Assert.ThrowsExactly<IOException>(() => GeneratedCacheFile.Write(path, 1, stream =>
                {
                    stream.WriteByte(42);
                    throw new IOException("Interrupted");
                }));
                Assert.AreEqual("old", File.ReadAllText(path));
                CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(directory));
                const string value = "{\"你好\":\"Hello\"}";
                GeneratedCacheFile.WriteJson(path, value);
                CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(value), File.ReadAllBytes(path));
            });
        }

        [TestMethod]
        public void LargeCache_ReadsMultibyteTextAndChecksDataPastTheFirstBuffer()
        {
            WithTempDirectory(directory =>
            {
                const string key = "测试文本";
                string contentPath = Path.Combine(directory, "content.json");
                string cachePath = OptimizedMatcherCache.GetCachePath(contentPath);
                string value = new string('译', 360000) + "文";
                var content = new Dictionary<string, string> { { key, value } };
                GeneratedCacheFile.WriteJson(contentPath, JsonConvert.SerializeObject(content));
                string fingerprint = OptimizedMatcherCache.CreateFingerprint(contentPath, "CHS");
                OptimizedMatcherCache.Save(cachePath, fingerprint, new OptimizedMatcher(content, "CHS"));

                Assert.IsTrue(OptimizedMatcherCache.TryLoad(cachePath, fingerprint, out var restored));
                Assert.AreEqual(value, restored.ContentDictionary[key]);

                content[key] = value.Substring(0, value.Length - 1) + "句";
                GeneratedCacheFile.WriteJson(contentPath, JsonConvert.SerializeObject(content));
                string changed = OptimizedMatcherCache.CreateFingerprint(contentPath, "CHS");
                Assert.AreNotEqual(fingerprint, changed);
                Assert.IsFalse(OptimizedMatcherCache.TryLoad(cachePath, changed, out _));

                File.AppendAllText(cachePath, "unexpected");
                Assert.IsFalse(OptimizedMatcherCache.TryLoad(cachePath, fingerprint, out _));
            });
        }

        [TestMethod]
        public void ForcedRefresh_KeepsExistingFilesOnFailureAndReplacesThemOnRetry()
        {
            WithTempDirectory(directory =>
            {
                string input = Path.Combine(directory, "TextMapCHS.json");
                string output = Path.Combine(directory, "TextMapEN.json");
                string pair = Path.Combine(directory, "pair.json");
                string cache = OptimizedMatcherCache.GetCachePath(pair);
                File.WriteAllText(input, "{\"1\":\"测试文本\"}");
                File.WriteAllText(output, "{\"1\":\"old\"}");
                MatchDataLoader.Load(input, output, pair, "CHS", "Traveler", false);
                var originalMap = File.ReadAllBytes(pair);
                var originalIndex = File.ReadAllBytes(cache);

                File.WriteAllText(output, "{");
                Assert.Throws<JsonException>(() =>
                    MatchDataLoader.Load(input, output, pair, "CHS", "Traveler", true));
                CollectionAssert.AreEqual(originalMap, File.ReadAllBytes(pair));
                CollectionAssert.AreEqual(originalIndex, File.ReadAllBytes(cache));

                File.WriteAllText(output, "{\"1\":\"new\"}");
                File.SetLastWriteTimeUtc(output, File.GetLastWriteTimeUtc(pair).AddMinutes(-1));
                var updated = MatchDataLoader.Load(input, output, pair, "CHS", "Traveler", true);
                Assert.AreEqual("new", updated.Content["测试文本"]);
                var cached = MatchDataLoader.Load(input, output, pair, "CHS", "Traveler", false);
                Assert.IsTrue(cached.LoadedFromMatcherCache);
                Assert.AreEqual("new", cached.Content["测试文本"]);
            });
        }

        [TestMethod]
        public void MatchDataLoader_UsesCacheOnSecondLoad()
        {
            WithTempDirectory(directory =>
            {
                string inputPath = Path.Combine(directory, "TextMapCHS.json");
                string outputPath = Path.Combine(directory, "TextMapEN.json");
                string contentPath = Path.Combine(directory, "TextMapCHS_TextMapEN.json");
                File.WriteAllText(inputPath, "{\"1\":\"你好世界\",\"2\":\"世界任务\"}");
                File.WriteAllText(outputPath, "{\"1\":\"hello\",\"2\":\"world quest\"}");

                LoadedMatchData first = MatchDataLoader.Load(
                    inputPath, outputPath, contentPath, "CHS", "Traveler", false);
                LoadedMatchData second = MatchDataLoader.Load(
                    inputPath, outputPath, contentPath, "CHS", "Traveler", false);

                Assert.IsFalse(first.LoadedFromMatcherCache);
                Assert.IsTrue(second.LoadedFromMatcherCache);
                Assert.AreEqual(first.Content.Count, second.Content.Count);
                AssertMatchEqual(first.Matcher, second.Matcher, "你好世界");
            });
        }

        [TestMethod]
        public void ManuallyUpdatedPackInvalidatesMergedOutputsAndMatcher()
        {
            WithTempDirectory(directory =>
            {
                string input = Path.Combine(directory, "TextMapCHS.json");
                string en = Path.Combine(directory, "TextMapEN.json");
                string jp = Path.Combine(directory, "TextMapJP.json");
                string content = Path.Combine(directory, "TextMapCHS_TextMapEN_TextMapJP.json");
                File.WriteAllText(input, "{\"1667057002\":\"这次由你来重启好吗？\"}");
                File.WriteAllText(en, "{\"1667057002\":\"Restart?\"}");
                File.WriteAllText(jp, "{\"1667057002\":\"old\"}");
                string output = GI_Subtitles.Common.VoiceContentHelper.BuildMultiOutputJson(input, en, jp);
                MatchDataLoader.Load(input, output, content, "CHS", "Traveler", false);
                File.SetLastWriteTimeUtc(output, DateTime.UtcNow.AddMinutes(-2));
                File.SetLastWriteTimeUtc(content, DateTime.UtcNow.AddMinutes(-1));
                File.WriteAllText(jp, "{\"1667057002\":\"再起動？\"}");
                output = GI_Subtitles.Common.VoiceContentHelper.BuildMultiOutputJson(input, en, jp);
                var updated = MatchDataLoader.Load(input, output, content, "CHS", "Traveler", false);
                Assert.IsFalse(updated.LoadedFromMatcherCache);
                Assert.AreEqual("Restart?\n再起動？", updated.Content["这次由你来重启好吗？"]);
                Assert.IsTrue(MatchDataLoader.Load(input, output, content, "CHS", "Traveler", false).LoadedFromMatcherCache);
            });
        }

        [TestMethod]
        public void CorruptCache_FallsBackToColdBuild()
        {
            WithTempDirectory(directory =>
            {
                string inputPath = Path.Combine(directory, "TextMapCHS.json");
                string outputPath = Path.Combine(directory, "TextMapEN.json");
                string contentPath = Path.Combine(directory, "TextMapCHS_TextMapEN.json");
                File.WriteAllText(inputPath, "{\"1\":\"测试文本\"}");
                File.WriteAllText(outputPath, "{\"1\":\"test text\"}");
                File.WriteAllText(contentPath, "{\"测试文本\":\"test text\"}");
                File.WriteAllBytes(OptimizedMatcherCache.GetCachePath(contentPath), new byte[] { 1, 2, 3 });

                LoadedMatchData result = MatchDataLoader.Load(
                    inputPath, outputPath, contentPath, "CHS", "Traveler", false);

                Assert.IsFalse(result.LoadedFromMatcherCache);
                AssertMatch(result.Matcher, "测试文本", "测试文本", "test text");
            });
        }

        [TestMethod]
        public void ChangedContentJson_InvalidatesMatcherCache()
        {
            WithTempDirectory(directory =>
            {
                string inputPath = Path.Combine(directory, "TextMapCHS.json");
                string outputPath = Path.Combine(directory, "TextMapEN.json");
                string contentPath = Path.Combine(directory, "TextMapCHS_TextMapEN.json");
                File.WriteAllText(inputPath, "{\"1\":\"第一版文本\"}");
                File.WriteAllText(outputPath, "{\"1\":\"version one\"}");

                LoadedMatchData first = MatchDataLoader.Load(
                    inputPath, outputPath, contentPath, "CHS", "Traveler", false);
                File.WriteAllText(contentPath, "{\"第二版文本\":\"version two\"}");
                LoadedMatchData changed = MatchDataLoader.Load(
                    inputPath, outputPath, contentPath, "CHS", "Traveler", false);

                Assert.IsFalse(first.LoadedFromMatcherCache);
                Assert.IsFalse(changed.LoadedFromMatcherCache);
                AssertMatch(changed.Matcher, "第二版文本", "第二版文本", "version two");
            });
        }

        private static void AssertMatchEqual(
            OptimizedMatcher expectedMatcher,
            OptimizedMatcher actualMatcher,
            string input)
        {
            string expected = expectedMatcher.FindClosestMatch(input, out string expectedKey);
            string actual = actualMatcher.FindClosestMatch(input, out string actualKey);
            Assert.AreEqual(expectedKey, actualKey);
            Assert.AreEqual(expected, actual);
        }

        private static void AssertMatch(
            OptimizedMatcher matcher,
            string input,
            string expectedKey,
            string expectedValue)
        {
            string actual = matcher.FindClosestMatch(input, out string actualKey);
            Assert.AreEqual(expectedKey, actualKey);
            Assert.AreEqual(expectedValue, actual);
        }

        private static void WithTempDirectory(Action<string> assertion)
        {
            string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                assertion(directory);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
