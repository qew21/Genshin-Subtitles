using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GI_Subtitles.Common;
using GI_Subtitles.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestZenlessTextMapSource
    {
        private const string DirectoryListing = @"[
            {""type"":""file"",""name"":""TextMap_EN_1TemplateTb.json"",""path"":""TextMap/TextMap_EN_1TemplateTb.json""},
            {""type"":""file"",""name"":""TextMap_JAOverwriteTemplateTb.json"",""path"":""TextMap/TextMap_JAOverwriteTemplateTb.json""},
            {""type"":""file"",""name"":""TextMap_ENTemplateTb.json"",""path"":""TextMap/TextMap_ENTemplateTb.json""},
            {""type"":""file"",""name"":""TextMap_EN_0TemplateTb.json"",""path"":""TextMap/TextMap_EN_0TemplateTb.json""},
            {""type"":""file"",""name"":""TextMap_ENOverwriteTemplateTb.json"",""path"":""TextMap/TextMap_ENOverwriteTemplateTb.json""},
            {""type"":""file"",""name"":""TextMap_JATemplateTb.json"",""path"":""TextMap/TextMap_JATemplateTb.json""},
            {""type"":""file"",""name"":""TextMap_Login_ENTemplateTb.json"",""path"":""TextMap/TextMap_Login_ENTemplateTb.json""},
            {""type"":""file"",""name"":""TextMapTemplateTb.json"",""path"":""TextMap/TextMapTemplateTb.json""},
            {""type"":""file"",""name"":""TextMapOverwriteTemplateTb.json"",""path"":""TextMap/TextMapOverwriteTemplateTb.json""},
            {""type"":""file"",""name"":""TextMap_LoginTemplateTb.json"",""path"":""TextMap/TextMap_LoginTemplateTb.json""},
            {""type"":""dir"",""name"":""TextMap_FRTemplateTb.json"",""path"":""TextMap/TextMap_FRTemplateTb.json""}
        ]";

        [TestMethod]
        public async Task EnglishDiscoverySelectsBaseAndOverwriteButExcludesOtherLanguagesAndLoginMaps()
        {
            TextMapDownloadPlan plan = await DiscoverAsync(DirectoryListing, "_EN");

            CollectionAssert.AreEqual(new[]
            {
                "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap_EN_0TemplateTb.json",
                "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap_EN_1TemplateTb.json"
            }, ToUrls(plan.MainFiles));
            CollectionAssert.AreEqual(new[]
            {
                "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap_ENOverwriteTemplateTb.json"
            }, ToUrls(plan.OverlayFiles));
            Assert.AreEqual(0, plan.MediumFiles.Count);
        }

        [TestMethod]
        public async Task ChineseDiscoveryUsesUnprefixedBaseAndOverwriteFiles()
        {
            TextMapDownloadPlan plan = await DiscoverAsync(DirectoryListing, string.Empty);

            CollectionAssert.AreEqual(new[]
            {
                "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMapTemplateTb.json"
            }, ToUrls(plan.MainFiles));
            CollectionAssert.AreEqual(new[]
            {
                "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMapOverwriteTemplateTb.json"
            }, ToUrls(plan.OverlayFiles));
        }

        [TestMethod]
        public async Task ChineseSimplifiedLanguageAliasesUseUnprefixedFiles()
        {
            TextMapDownloadPlan plan = await DiscoverAsync(DirectoryListing, "CHS");

            CollectionAssert.AreEqual(new[]
            {
                "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMapTemplateTb.json"
            }, ToUrls(plan.MainFiles));
        }

        [TestMethod]
        public async Task LegacyOverwriteSuffixStillSelectsTheCompleteJapaneseLanguageSet()
        {
            TextMapDownloadPlan plan = await DiscoverAsync(DirectoryListing, "_JAOverwrite");

            CollectionAssert.AreEqual(new[]
            {
                "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap_JATemplateTb.json"
            }, ToUrls(plan.MainFiles));
            CollectionAssert.AreEqual(new[]
            {
                "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap_JAOverwriteTemplateTb.json"
            }, ToUrls(plan.OverlayFiles));
        }

        [TestMethod]
        public async Task MissingOverwriteLayerIsRejectedInsteadOfSilentlyDroppingCoverage()
        {
            const string mainOnly = @"[
                {""type"":""file"",""name"":""TextMap_ENTemplateTb.json"",""path"":""TextMap/TextMap_ENTemplateTb.json""}
            ]";

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                async () => await DiscoverAsync(mainOnly, "_EN"));
        }

        private static async Task<TextMapDownloadPlan> DiscoverAsync(string listing, string language)
        {
            using (var client = new HttpClient(new DirectoryListingHandler(listing)))
            {
                return await ZenlessTextMapSource.DiscoverAsync(
                    client,
                    new Uri(GameConfigStore.ZenlessTextMapFileListUrl),
                    GameConfigStore.ZenlessTextMapFileUrlTemplate,
                    language);
            }
        }

        private static string[] ToUrls(System.Collections.Generic.IReadOnlyList<Uri> uris)
        {
            var urls = new string[uris.Count];
            for (int index = 0; index < uris.Count; index++)
            {
                urls[index] = uris[index].AbsoluteUri;
            }
            return urls;
        }

        private sealed class DirectoryListingHandler : HttpMessageHandler
        {
            private readonly string _json;

            public DirectoryListingHandler(string json)
            {
                _json = json;
            }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_json, Encoding.UTF8, "application/json")
                });
            }
        }
    }
}
