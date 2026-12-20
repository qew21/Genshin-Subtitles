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
        public void SilverPalaceMigratesOldDefaultsOnlyOnce()
        {
            const string old = "https://raw.githubusercontent.com/mc-ctrl/SilverPalaceWiki/main/WikiOutput/commissions_dialogues.json";
            var config = new GameConfig
            {
                RepoUrl = "https://github.com/mc-ctrl/SilverPalaceWiki/commits/main.atom",
                InputUrlTemplate = old, OutputUrlTemplate = old
            };
            Assert.IsTrue(GameConfigStore.MigrateKnownRepository("SilverPalace", config));
            Assert.IsFalse(GameConfigStore.MigrateKnownRepository("SilverPalace", config));
            var fresh = StoryTextMapSource.CreateConfig("SilverPalace");
            Assert.AreEqual(fresh.RepoUrl, config.RepoUrl);
            foreach (var pair in new Dictionary<string, string>
                { ["CHS"] = "zh", ["EN"] = "en", ["JP"] = "ja", ["KR"] = "ko" })
            {
                string url = fresh.GetDownloadUrl(pair.Key);
                StringAssert.EndsWith(url, "/BinData/c_scenario_" + pair.Value + ".json");
                Assert.AreEqual(url, config.GetDownloadUrl(pair.Key, false));
                Assert.IsTrue(SilverPalaceTextMapSource.IsBuiltIn(new System.Uri(url), pair.Key));
            }

            var custom = new GameConfig { InputUrlTemplate = old, OutputUrlTemplate = "https://example.com/custom" };
            Assert.IsTrue(GameConfigStore.MigrateKnownRepository("SilverPalace", custom));
            Assert.AreEqual("https://example.com/custom", custom.OutputUrlTemplate);
            Assert.IsFalse(GameConfigStore.SupportsLanguage("SilverPalace", "CHT"));
        }

        [TestMethod]
        public void SilverPalaceRequiresConsistentChapterLists()
        {
            var tree = new JArray();
            foreach (string locale in new[] { "zh", "en", "ja", "ko" })
            {
                foreach (string chapter in new[] { "c_scenario_chapter703", "c_scenario", "c_other" })
                    tree.Add(new JObject { ["type"] = "blob", ["path"] = chapter + "_" + locale + ".json" });
            }
            var root = new JObject { ["tree"] = tree, ["truncated"] = false };
            CollectionAssert.AreEqual(new[] { "c_scenario", "c_scenario_chapter703" },
                SilverPalaceTextMapSource.ReadChapters(new StringReader(root.ToString())));
            root["truncated"] = true;
            Assert.ThrowsExactly<InvalidDataException>(() =>
                SilverPalaceTextMapSource.ReadChapters(new StringReader(root.ToString())));
            root["truncated"] = false;
            tree.RemoveAt(0);
            Assert.ThrowsExactly<InvalidDataException>(() =>
                SilverPalaceTextMapSource.ReadChapters(new StringReader(root.ToString())));
        }

        [TestMethod]
        public void SilverPalacePreservesChapterCollisionsAndRejectsMalformedRows()
        {
            var map = new Dictionary<string, string>();
            var rows = JArray.Parse("[{ID:1667057002,TransInfo:'这次由你来重启好吗？'},{ID:2},{ID:3,TransInfo:' '}]");
            Assert.AreEqual(2, SilverPalaceTextMapSource.MergeChapter(map, "c_scenario_chapter703", rows));
            Assert.AreEqual("这次由你来重启好吗？", map["1667057002"]);
            SilverPalaceTextMapSource.MergeChapter(map, "c_scenario_chapter001", JArray.Parse("[{ID:550001001,TransInfo:'A'}]"));
            SilverPalaceTextMapSource.MergeChapter(map, "c_scenario_chapter800", JArray.Parse("[{ID:550001001,TransInfo:'B'}]"));
            Assert.AreEqual(3, map.Count);
            foreach (var invalid in new[] { "[]", "[{ID:1}]", "[{ID:1,TransInfo:null}]", "[{ID:1667057002,TransInfo:'other'}]" })
                Assert.ThrowsExactly<InvalidDataException>(() =>
                    SilverPalaceTextMapSource.MergeChapter(map, "c_scenario", JArray.Parse(invalid)));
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
