using System.Collections.Generic;
using System.IO;
using GI_Subtitles.Common;
using GI_Subtitles.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace GI_Test
{
    [TestClass]
    public class TestStoryTextMapSource
    {
        [TestMethod]
        public void ExistingGameListKeepsCustomNamesAndAddsMissingGameOnce()
        {
            var custom = new GameMetadata { Name = "SilverPalace" };
            var games = new List<GameMetadata> { custom, new GameMetadata { Name = "Custom" } };
            StoryTextMapSource.AddMissingGames(games);
            StoryTextMapSource.AddMissingGames(games);
            Assert.AreSame(custom, games[0]);
            Assert.AreEqual(3, games.Count);
            Assert.AreEqual("AzurPromilia", games[2].Name);
        }

        [TestMethod]
        public void SilverPalaceUsesSingleDialogueTableForAllFourLanguages()
        {
            var config = StoryTextMapSource.CreateConfig("SilverPalace");
            var table = JObject.Parse("{stats:{total_texts:1},texts:{'1330098002':{zh:'内部状态',en:'unstable',ja:'不安定',ko:'불안정'}}}");
            foreach (var pair in new Dictionary<string, string>
                { ["CHS"] = "内部状态", ["EN"] = "unstable", ["JP"] = "不安定", ["KR"] = "불안정" })
            {
                Assert.AreEqual("https://raw.githubusercontent.com/mc-ctrl/SilverPalaceWiki/main/WikiOutput/commissions_dialogues.json",
                    config.GetDownloadUrl(pair.Key, false));
                Assert.AreEqual(pair.Value, StoryTextMapSource.Extract(table, "SilverPalace", pair.Key)["1330098002"]);
            }
            Assert.IsFalse(GameConfigStore.SupportsLanguage("SilverPalace", "CHT"));
            table["stats"]["total_texts"] = 2;
            Assert.ThrowsExactly<InvalidDataException>(() => StoryTextMapSource.Extract(table, "SilverPalace", "JP"));
            table["stats"]["total_texts"] = 1;
            table["texts"]["1330098002"]["ja"] = null;
            Assert.ThrowsExactly<InvalidDataException>(() => StoryTextMapSource.Extract(table, "SilverPalace", "JP"));
        }

        [TestMethod]
        public void AzurPromiliaKeepsLongKeysAndOmitsUnusedOptions()
        {
            var config = StoryTextMapSource.CreateConfig("AzurPromilia");
            StringAssert.EndsWith(config.GetDownloadUrl("CHS"), "/CN/tables/story_text.json");
            StringAssert.EndsWith(config.GetDownloadUrl("JP", false), "/JP/tables/story_text.json");
            var table = JObject.Parse("{name:'story_text',texts:{'ja-JP':{'128935352017617920':'テスト','2':''}}}");
            var map = StoryTextMapSource.Extract(table, "AzurPromilia", "JP");
            Assert.AreEqual(1, map.Count);
            Assert.AreEqual("テスト", map["128935352017617920"]);
            Assert.ThrowsExactly<InvalidDataException>(() => StoryTextMapSource.Extract(table, "AzurPromilia", "CHS"));
            Assert.IsFalse(GameConfigStore.SupportsLanguage("AzurPromilia", "EN"));
            Assert.IsFalse(GameConfigStore.SupportsLanguage("AzurPromilia", "KR"));
        }
    }
}
