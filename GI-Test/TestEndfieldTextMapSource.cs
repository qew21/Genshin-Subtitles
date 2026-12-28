using System;
using System.IO;
using System.Linq;
using GI_Subtitles.Common;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestEndfieldTextMapSource
    {
        [TestMethod]
        public void Manifest_DiscoversEveryLocaleChunkInDeclaredOrder()
        {
            var firstChunk = new Uri(
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/th/000.json");
            const string manifest = @"{
                ""locales"": {
                    ""th"": {
                        ""entryCount"": 10,
                        ""chunks"": [
                            {""file"":""th/000.json"",""count"":3},
                            {""file"":""th/001.json"",""count"":3},
                            {""file"":""th/002.json"",""count"":2},
                            {""file"":""th/003.json"",""count"":2}
                        ]
                    }
                }
            }";

            string[] urls = EndfieldTextMapSource.ParseChunkUris(firstChunk, manifest)
                .Select(uri => uri.AbsoluteUri)
                .ToArray();

            CollectionAssert.AreEqual(new[]
            {
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/th/000.json",
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/th/001.json",
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/th/002.json",
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/th/003.json"
            }, urls);
        }

        [TestMethod]
        public void FirstChunk_BuildsSiblingManifestUri()
        {
            var firstChunk = new Uri(
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/zh-CN/000.json");

            Assert.IsTrue(EndfieldTextMapSource.TryCreateManifestUri(
                firstChunk, out Uri manifestUri));
            Assert.AreEqual(
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/manifest.json",
                manifestUri.AbsoluteUri);
        }

        [TestMethod]
        public void AssetsSource_DiscoversManifestAndEveryChunkInDeclaredOrder()
        {
            const string root = "https://raw.githubusercontent.com/cmyyx/cep-assets/main/";
            var firstChunk = new Uri(root + "zh-CN/000.json");
            const string manifest = @"{
                ""locales"": {
                    ""zh-CN"": {
                        ""entryCount"": 6,
                        ""chunks"": [
                            {""file"":""zh-CN/000.json"",""count"":2},
                            {""file"":""zh-CN/002.json"",""count"":3},
                            {""file"":""zh-CN/001.json"",""count"":1}
                        ]
                    }
                }
            }";

            Assert.IsTrue(EndfieldTextMapSource.TryCreateManifestUri(firstChunk, out Uri manifestUri));
            Assert.AreEqual(root + "manifest.json", manifestUri.AbsoluteUri);
            var chunks = EndfieldTextMapSource.ParseChunkUris(firstChunk, manifest, out var counts);
            CollectionAssert.AreEqual(
                new[] { root + "zh-CN/000.json", root + "zh-CN/002.json", root + "zh-CN/001.json" },
                chunks.Select(uri => uri.AbsoluteUri).ToArray());
            CollectionAssert.AreEqual(new[] { 2, 3, 1 }, counts.ToArray());
        }

        [TestMethod]
        [DataRow("null")]
        [DataRow("{\"file\":\"en/000.json\",\"count\":1}")]
        [DataRow("{\"file\":\"en/001.json\",\"count\":1.25}")]
        public void ManifestRejectsMalformedOrDuplicateChunks(string extraChunk)
        {
            var first = new Uri("https://raw.githubusercontent.com/cmyyx/cep-assets/main/en/000.json");
            string json = "{\"locales\":{\"en\":{\"chunks\":[{\"file\":\"en/000.json\",\"count\":1}," +
                extraChunk + "]}}}";
            Assert.ThrowsExactly<InvalidOperationException>(() => EndfieldTextMapSource.ParseChunkUris(first, json));
        }

        [TestMethod]
        [DataRow("{\"1\":\"first\"}", null)]
        [DataRow("{\"1\":\"first\",\"2\":\"\"}", "{\"3\":\"third\"}")]
        [DataRow("{\"1\":\"first\"}", "{\"2\":\"second\",\"3\":\"third\",\"4\":\"fourth\"}")]
        [DataRow("{\"1\":\"first\",\"2\":\"\"}", "{\"2\":\"second\",\"3\":\"third\"}")]
        public void ManifestCountsCheckedPerDownloadedChunkBeforeRewriteAndOnRetry(string main, string extra)
        {
            var first = new Uri("https://raw.githubusercontent.com/cmyyx/cep-assets/main/en/000.json");
            string json = "{\"locales\":{\"en\":{\"chunks\":[{\"file\":\"en/000.json\",\"count\":2}" +
                (extra == null ? "" : ",{\"file\":\"en/001.json\",\"count\":2}") + "]}}}";
            EndfieldTextMapSource.ParseChunkUris(first, json, out var counts);
            string primary = Path.GetTempFileName();
            string secondary = primary + ".part1";
            var others = extra == null ? Array.Empty<string>() : new[] { secondary };
            try
            {
                File.WriteAllText(primary, main);
                if (extra != null) File.WriteAllText(secondary, extra);
                Action merge = () => TextMapNormalizer.MergeIdContentArrayFiles(
                    primary, others, allowEmptyPatches: false, expectedCounts: counts);
                var error = Assert.ThrowsExactly<InvalidDataException>(merge);
                StringAssert.Contains(error.Message, Path.GetFileName(primary));
                Assert.AreEqual(main, File.ReadAllText(primary));
                Assert.IsFalse(File.Exists(primary + ".normalized"));

                // Empty translations still occupy an ID in the manifest.
                File.WriteAllText(primary, "{\"1\":\"first\",\"2\":\"\"}");
                if (extra != null) File.WriteAllText(secondary, "{\"3\":\"third\",\"4\":\"fourth\"}");
                merge();
                string result = File.ReadAllText(primary);
                StringAssert.Contains(result, "\"2\":\"\"");
                if (extra != null) StringAssert.Contains(result, "\"4\":\"fourth\"");
            }
            finally
            {
                File.Delete(primary);
                File.Delete(secondary);
            }
        }

        [TestMethod]
        public void CustomSource_DoesNotEnableManifestDownloads()
        {
            var custom = new Uri("https://raw.githubusercontent.com/example/cep-assets/main/en/000.json");
            Assert.IsFalse(EndfieldTextMapSource.TryCreateManifestUri(custom, out _));
        }

        [TestMethod]
        public void ManifestEntryCountMismatch_IsRejected()
        {
            var firstChunk = new Uri(
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/en/000.json");
            const string manifest = @"{
                ""locales"": {
                    ""en"": {
                        ""entryCount"": 2,
                        ""chunks"": [{""file"":""en/000.json"",""count"":1}]
                    }
                }
            }";

            Assert.ThrowsExactly<InvalidOperationException>(() =>
                EndfieldTextMapSource.ParseChunkUris(firstChunk, manifest));
        }
    }
}
