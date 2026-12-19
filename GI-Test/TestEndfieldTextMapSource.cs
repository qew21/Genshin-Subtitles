using System;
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
            CollectionAssert.AreEqual(
                new[] { root + "zh-CN/000.json", root + "zh-CN/002.json", root + "zh-CN/001.json" },
                EndfieldTextMapSource.ParseChunkUris(firstChunk, manifest)
                    .Select(uri => uri.AbsoluteUri).ToArray());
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
