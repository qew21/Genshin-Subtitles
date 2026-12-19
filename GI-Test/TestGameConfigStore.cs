using System;
using System.IO;
using GI_Subtitles.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace GI_Test
{
    [TestClass]
    public class TestGameConfigStore
    {
        [TestMethod]
        public void MissingTargetConfig_CreatesFreshConfigInsteadOfReusingPreviousGame()
        {
            string tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);

            try
            {
                string genshinPath = Path.Combine(tempDirectory, "Genshin.json");
                string starRailPath = Path.Combine(tempDirectory, "StarRail.json");
                var genshinConfig = new GameConfig { RepoUrl = "genshin-repository" };
                File.WriteAllText(genshinPath, JsonConvert.SerializeObject(genshinConfig));

                GameConfig first = GameConfigStore.LoadOrCreate(
                    genshinPath,
                    () => new GameConfig { RepoUrl = "unexpected-default" });
                GameConfig second = GameConfigStore.LoadOrCreate(
                    starRailPath,
                    () => new GameConfig { RepoUrl = "starrail-default" });

                Assert.AreEqual("genshin-repository", first.RepoUrl);
                Assert.AreEqual("starrail-default", second.RepoUrl);
                Assert.AreNotSame(first, second);
                Assert.IsTrue(File.Exists(starRailPath));
            }
            finally
            {
                Directory.Delete(tempDirectory, true);
            }
        }

        [TestMethod]
        public void LegacyWutheringRepository_IsMigratedToArikatsuHead()
        {
            var config = new GameConfig
            {
                RepoUrl = "https://github.com/Dimbreath/WutheringData/commits/master.atom",
                RepoType = "GitHubAtom",
                InputUrlTemplate = "https://raw.githubusercontent.com/Dimbreath/WutheringData/refs/heads/master/TextMap/{Language}/MultiText.json",
                OutputUrlTemplate = "https://raw.githubusercontent.com/Dimbreath/WutheringData/refs/heads/master/TextMap/{Language}/MultiText.json"
            };

            Assert.IsTrue(GameConfigStore.MigrateWutheringRepository(config));
            Assert.AreEqual(GameConfigStore.WutheringRepoUrl, config.RepoUrl);
            Assert.AreEqual(GameConfigStore.WutheringTextMapUrlTemplate, config.InputUrlTemplate);
            Assert.AreEqual(GameConfigStore.WutheringTextMapUrlTemplate, config.OutputUrlTemplate);
            Assert.IsFalse(GameConfigStore.MigrateWutheringRepository(config));
        }

        [TestMethod]
        public void CustomWutheringRepository_IsPreserved()
        {
            var config = new GameConfig
            {
                RepoUrl = "https://example.com/custom.atom",
                InputUrlTemplate = "https://example.com/{Language}.json",
                OutputUrlTemplate = "https://example.com/{Language}.json"
            };

            Assert.IsFalse(GameConfigStore.MigrateWutheringRepository(config));
            Assert.AreEqual("https://example.com/custom.atom", config.RepoUrl);
            Assert.AreEqual("https://example.com/{Language}.json", config.InputUrlTemplate);
        }

        [TestMethod]
        public void LegacyEndfieldRepository_IsMigratedToCepChunks()
        {
            var config = new GameConfig
            {
                RepoUrl = "https://github.com/XiaBei-cy/EndfieldData/commits/master.atom",
                RepoType = "GitHubAtom",
                InputUrlTemplate = "https://raw.githubusercontent.com/XiaBei-cy/EndfieldData/refs/heads/master/i18n/I18nTextTable_{Language}.json",
                OutputUrlTemplate = "https://raw.githubusercontent.com/XiaBei-cy/EndfieldData/refs/heads/master/i18n/I18nTextTable_{Language}.json",
                LanguageMapping = new System.Collections.Generic.Dictionary<string, string>
                {
                    ["CHS"] = "CN",
                    ["PT"] = "PT"
                }
            };

            Assert.IsTrue(GameConfigStore.MigrateEndfieldRepository(config));
            Assert.AreEqual(GameConfigStore.EndfieldRepoUrl, config.RepoUrl);
            Assert.AreEqual(GameConfigStore.EndfieldTextMapUrlTemplate, config.InputUrlTemplate);
            Assert.AreEqual("zh-CN", config.LanguageMapping["CHS"]);
            Assert.AreEqual("zh-TW", config.LanguageMapping["CHT"]);
            Assert.AreEqual("pt-BR", config.LanguageMapping["PT"]);
            Assert.AreEqual("es-MX", config.LanguageMapping["ES"]);
            Assert.IsFalse(GameConfigStore.MigrateEndfieldRepository(config));
        }

        [TestMethod]
        public void FormerCepDefault_IsPersistedToAssetsWithoutChangingTheCustomSide()
        {
            const string oldTemplate =
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/{Language}/000.json";
            const string customTemplate =
                "https://raw.githubusercontent.com/cmyyx/cep/custom/public/game-i18n/{Language}/000.json";
            AssertLegacyCacheIsMigratedAndPersisted(
                "Endfield",
                new GameConfig
                {
                    RepoUrl = "https://github.com/cmyyx/cep/commits/main/public/game-i18n.atom",
                    InputUrlTemplate = oldTemplate,
                    OutputUrlTemplate = customTemplate,
                    LanguageMapping = new System.Collections.Generic.Dictionary<string, string>
                    {
                        ["EN"] = "en",
                        ["CHS"] = "custom-zh"
                    }
                },
                persisted =>
                {
                    Assert.AreEqual(GameConfigStore.EndfieldRepoUrl, persisted.RepoUrl);
                    Assert.AreEqual("GitHubAtom", persisted.RepoType);
                    Assert.AreEqual(GameConfigStore.EndfieldTextMapUrlTemplate, persisted.InputUrlTemplate);
                    Assert.AreEqual(customTemplate, persisted.OutputUrlTemplate);
                    Assert.AreEqual("custom-zh", persisted.LanguageMapping["CHS"]);
                    Assert.IsFalse(GameConfigStore.MigrateEndfieldRepository(persisted));
                });
        }

        [TestMethod]
        public void FormerCepOutput_IsMigratedWithoutChangingCustomFeedOrInput()
        {
            const string customFeed = "https://github.com/cmyyx/cep/commits/custom.atom";
            const string customTemplate =
                "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/{Language}/001.json";
            var config = new GameConfig
            {
                RepoUrl = customFeed,
                RepoType = "Custom",
                InputUrlTemplate = customTemplate,
                OutputUrlTemplate = "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/{Language}/000.json"
            };

            Assert.IsTrue(GameConfigStore.MigrateEndfieldRepository(config));
            Assert.AreEqual(customFeed, config.RepoUrl);
            Assert.AreEqual("Custom", config.RepoType);
            Assert.AreEqual(customTemplate, config.InputUrlTemplate);
            Assert.AreEqual(GameConfigStore.EndfieldTextMapUrlTemplate, config.OutputUrlTemplate);
            Assert.IsFalse(GameConfigStore.MigrateEndfieldRepository(config));
        }

        [TestMethod]
        public void CustomEndfieldRepository_IsPreserved()
        {
            var config = new GameConfig
            {
                RepoUrl = "https://example.com/custom.atom",
                InputUrlTemplate = "https://example.com/{Language}.json",
                OutputUrlTemplate = "https://example.com/{Language}.json"
            };

            Assert.IsFalse(GameConfigStore.MigrateEndfieldRepository(config));
            Assert.AreEqual("https://example.com/custom.atom", config.RepoUrl);
            Assert.AreEqual("https://example.com/{Language}.json", config.InputUrlTemplate);
        }

        [TestMethod]
        public void OfficialStarRailRepository_IsMigratedToLanguageCatalog()
        {
            var config = new GameConfig
            {
                RepoUrl = "https://gitlab.com/Dimbreath/turnbasedgamedata/-/refs/main/logs_tree/?format=json",
                RepoType = "GitLab",
                InputUrlTemplate = "https://gitlab.com/Dimbreath/turnbasedgamedata/-/raw/main/TextMap/TextMap{Language}.json?inline=false",
                OutputUrlTemplate = "https://gitlab.com/Dimbreath/turnbasedgamedata/-/raw/main/TextMap/TextMap{Language}.json?inline=false"
            };

            Assert.IsTrue(GameConfigStore.MigrateStarRailRepository(config));
            Assert.AreEqual(GameConfigStore.StarRailTextMapFileListUrl, config.TextMapFileListUrl);
            Assert.AreEqual(GameConfigStore.StarRailTextMapFileUrlTemplate, config.TextMapFileUrlTemplate);
            Assert.IsFalse(GameConfigStore.MigrateStarRailRepository(config));
        }

        [TestMethod]
        public void CustomStarRailLanguageFiles_AreNotReplacedByOfficialCatalog()
        {
            var config = new GameConfig
            {
                RepoUrl = "https://gitlab.com/Dimbreath/turnbasedgamedata/-/refs/main/logs_tree/?format=json",
                InputUrlTemplate = "https://example.com/custom-input-{Language}.json",
                OutputUrlTemplate = "https://example.com/custom-output-{Language}.json"
            };

            Assert.IsFalse(GameConfigStore.MigrateStarRailRepository(config));
            Assert.IsNull(config.TextMapFileListUrl);
            Assert.AreEqual("https://example.com/custom-input-{Language}.json", config.InputUrlTemplate);
        }

        [TestMethod]
        public void OfficialZenlessRepository_IsMigratedToLanguageCatalog()
        {
            var config = new GameConfig
            {
                RepoUrl = "https://git.mero.moe/dimbreath/ZenlessData",
                RepoType = "ZenlessGitMero",
                InputUrlTemplate = "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap{Language}TemplateTb.json",
                OutputUrlTemplate = "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap{Language}TemplateTb.json"
            };

            Assert.IsTrue(GameConfigStore.MigrateZenlessRepository(config));
            Assert.AreEqual(GameConfigStore.ZenlessTextMapFileListUrl, config.TextMapFileListUrl);
            Assert.AreEqual(GameConfigStore.ZenlessTextMapFileUrlTemplate, config.TextMapFileUrlTemplate);
            Assert.IsFalse(GameConfigStore.MigrateZenlessRepository(config));
        }

        [TestMethod]
        public void CustomZenlessLanguageFiles_AreNotReplacedByOfficialCatalog()
        {
            var config = new GameConfig
            {
                RepoUrl = "https://git.mero.moe/dimbreath/ZenlessData",
                InputUrlTemplate = "https://example.com/custom-input-{Language}.json",
                OutputUrlTemplate = "https://example.com/custom-output-{Language}.json"
            };

            Assert.IsFalse(GameConfigStore.MigrateZenlessRepository(config));
            Assert.IsNull(config.TextMapFileListUrl);
            Assert.AreEqual("https://example.com/custom-output-{Language}.json", config.OutputUrlTemplate);
        }

        [TestMethod]
        [DataRow("StarRail", "https://gitlab.com/Dimbreath/turnbasedgamedata/-/raw/0123456789abcdef0123456789abcdef01234567/TextMap/TextMap{Language}.json?inline=false")]
        [DataRow("StarRail", "https://gitlab.com/Dimbreath/turnbasedgamedata/-/raw/main/TextMap/TextMapMain{Language}.json?inline=false")]
        [DataRow("Zenless", "https://git.mero.moe/dimbreath/ZenlessData/raw/commit/0123456789abcdef0123456789abcdef01234567/TextMap/TextMap{Language}TemplateTb.json")]
        [DataRow("Zenless", "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap{Language}OverwriteTemplateTb.json")]
        public void CustomFilesInTheDefaultRepository_KeepTheirDirectUrls(string game, string customUrl)
        {
            string defaultUrl = game == "StarRail"
                ? GameConfigStore.StarRailLegacyTextMapUrlTemplate
                : GameConfigStore.ZenlessLegacyTextMapUrlTemplate;
            var config = new GameConfig { InputUrlTemplate = defaultUrl, OutputUrlTemplate = customUrl };

            Assert.IsFalse(GameConfigStore.MigrateKnownRepository(game, config));
            Assert.IsNull(config.TextMapFileListUrl);
            Assert.AreEqual(customUrl, config.OutputUrlTemplate);
        }

        [TestMethod]
        public void ZenlessCatalogWithOldLimitQuery_IsMigrated()
        {
            var config = new GameConfig
            {
                InputUrlTemplate = GameConfigStore.ZenlessLegacyTextMapUrlTemplate,
                OutputUrlTemplate = GameConfigStore.ZenlessLegacyTextMapUrlTemplate,
                TextMapFileListUrl = GameConfigStore.ZenlessTextMapFileListUrl + "&limit=100",
                TextMapFileUrlTemplate = GameConfigStore.ZenlessTextMapFileUrlTemplate
            };

            Assert.IsTrue(GameConfigStore.MigrateZenlessRepository(config));
            Assert.AreEqual(GameConfigStore.ZenlessTextMapFileListUrl, config.TextMapFileListUrl);
            Assert.IsFalse(GameConfigStore.MigrateZenlessRepository(config));
        }

        [TestMethod]
        public void ZenlessTraditionalChinese_UsesUpstreamFileName()
        {
            var config = new GameConfig
            {
                OutputUrlTemplate = "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap{Language}TemplateTb.json",
                LanguageMapping = GameConfigStore.CreateZenlessLanguageMapping()
            };

            Assert.AreEqual(
                "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap_CHTTemplateTb.json",
                config.GetDownloadUrl("CHT", false));
        }

        [TestMethod]
        public void LegacyZenlessLanguageMapping_AddsTraditionalChineseSuffix()
        {
            var config = new GameConfig
            {
                LanguageMapping = new System.Collections.Generic.Dictionary<string, string>
                {
                    ["KR"] = "_KO"
                }
            };

            Assert.IsTrue(GameConfigStore.MigrateZenlessLanguageMapping(config));
            Assert.AreEqual("_KO", config.LanguageMapping["KR"]);
            Assert.AreEqual("_CHT", config.LanguageMapping["CHT"]);
            Assert.IsFalse(GameConfigStore.MigrateZenlessLanguageMapping(config));
        }

        [TestMethod]
        public void LegacyWutheringCache_IsMigratedAndPersisted()
        {
            AssertLegacyCacheIsMigratedAndPersisted(
                "Wuthering",
                new GameConfig
                {
                    RepoUrl = "https://github.com/Dimbreath/WutheringData/commits/master.atom",
                    InputUrlTemplate = "https://raw.githubusercontent.com/Dimbreath/WutheringData/master/TextMap/{Language}/MultiText.json",
                    OutputUrlTemplate = "https://raw.githubusercontent.com/Dimbreath/WutheringData/master/TextMap/{Language}/MultiText.json"
                },
                persisted =>
                {
                    Assert.AreEqual(GameConfigStore.WutheringRepoUrl, persisted.RepoUrl);
                    Assert.AreEqual(GameConfigStore.WutheringTextMapUrlTemplate, persisted.InputUrlTemplate);
                    Assert.AreEqual(GameConfigStore.WutheringTextMapUrlTemplate, persisted.OutputUrlTemplate);
                });
        }

        [TestMethod]
        public void LegacyEndfieldCache_IsMigratedAndPersisted()
        {
            AssertLegacyCacheIsMigratedAndPersisted(
                "Endfield",
                new GameConfig
                {
                    RepoUrl = "https://github.com/XiaBei-cy/EndfieldData/commits/master.atom",
                    InputUrlTemplate = "https://raw.githubusercontent.com/XiaBei-cy/EndfieldData/master/i18n/I18nTextTable_{Language}.json",
                    OutputUrlTemplate = "https://raw.githubusercontent.com/XiaBei-cy/EndfieldData/master/i18n/I18nTextTable_{Language}.json"
                },
                persisted =>
                {
                    Assert.AreEqual(GameConfigStore.EndfieldRepoUrl, persisted.RepoUrl);
                    Assert.AreEqual(GameConfigStore.EndfieldTextMapUrlTemplate, persisted.InputUrlTemplate);
                    Assert.AreEqual(GameConfigStore.EndfieldTextMapUrlTemplate, persisted.OutputUrlTemplate);
                    Assert.AreEqual("zh-CN", persisted.LanguageMapping["CHS"]);
                    Assert.AreEqual("pt-BR", persisted.LanguageMapping["PT"]);
                });
        }

        [TestMethod]
        public void LegacyStarRailCache_IsMigratedAndPersisted()
        {
            AssertLegacyCacheIsMigratedAndPersisted(
                "StarRail",
                new GameConfig
                {
                    RepoUrl = "https://gitlab.com/Dimbreath/turnbasedgamedata/-/refs/main/logs_tree/?format=json",
                    InputUrlTemplate = "https://gitlab.com/Dimbreath/turnbasedgamedata/-/raw/main/TextMap/TextMap{Language}.json?inline=false",
                    OutputUrlTemplate = "https://gitlab.com/Dimbreath/turnbasedgamedata/-/raw/main/TextMap/TextMap{Language}.json?inline=false"
                },
                persisted =>
                {
                    Assert.AreEqual(GameConfigStore.StarRailTextMapFileListUrl, persisted.TextMapFileListUrl);
                    Assert.AreEqual(GameConfigStore.StarRailTextMapFileUrlTemplate, persisted.TextMapFileUrlTemplate);
                });
        }

        [TestMethod]
        public void LegacyZenlessCache_IsMigratedAndPersisted()
        {
            AssertLegacyCacheIsMigratedAndPersisted(
                "Zenless",
                new GameConfig
                {
                    RepoUrl = "https://git.mero.moe/dimbreath/ZenlessData",
                    InputUrlTemplate = "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap{Language}TemplateTb.json",
                    OutputUrlTemplate = "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap{Language}TemplateTb.json"
                },
                persisted =>
                {
                    Assert.AreEqual(GameConfigStore.ZenlessTextMapFileListUrl, persisted.TextMapFileListUrl);
                    Assert.AreEqual(GameConfigStore.ZenlessTextMapFileUrlTemplate, persisted.TextMapFileUrlTemplate);
                });
        }

        private static void AssertLegacyCacheIsMigratedAndPersisted(
            string gameName,
            GameConfig legacyConfig,
            Action<GameConfig> assertPersisted)
        {
            string tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);

            try
            {
                string configPath = Path.Combine(tempDirectory, gameName + ".json");
                File.WriteAllText(configPath, JsonConvert.SerializeObject(legacyConfig));
                GameConfig loaded = GameConfigStore.LoadOrCreate(configPath, () => new GameConfig());

                Assert.IsTrue(GameConfigStore.MigrateCachedRepository(configPath, gameName, loaded));

                GameConfig persisted = JsonConvert.DeserializeObject<GameConfig>(File.ReadAllText(configPath));
                assertPersisted(persisted);
                Assert.IsFalse(GameConfigStore.MigrateCachedRepository(configPath, gameName, persisted));
            }
            finally
            {
                Directory.Delete(tempDirectory, true);
            }
        }
    }
}
