using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace GI_Subtitles.Models
{
    /// <summary>
    /// Stateless persistence for per-game configuration files.
    /// </summary>
    public static class GameConfigStore
    {
        public const string WutheringRepoUrl =
            "https://github.com/Arikatsu/WutheringWaves_Data/commits.atom";
        public const string WutheringTextMapUrlTemplate =
            "https://raw.githubusercontent.com/Arikatsu/WutheringWaves_Data/HEAD/Textmaps/{Language}/multi_text/MultiText.json";
        public const string EndfieldRepoUrl =
            "https://github.com/cmyyx/cep-assets/commits/main.atom";
        public const string EndfieldTextMapUrlTemplate =
            "https://raw.githubusercontent.com/cmyyx/cep-assets/main/{Language}/000.json";
        private const string LegacyCepEndfieldRepoUrl =
            "https://github.com/cmyyx/cep/commits/main/public/game-i18n.atom";
        private const string LegacyCepEndfieldTextMapUrlTemplate =
            "https://raw.githubusercontent.com/cmyyx/cep/main/public/game-i18n/{Language}/000.json";
        private const string LegacyXiaBeiEndfieldRepoUrl =
            "https://github.com/XiaBei-cy/EndfieldData/commits/master.atom";
        public const string GenshinTextMapFileListUrl =
            "https://gitlab.com/api/v4/projects/Dimbreath%2Fanimegamedata2/repository/tree?path=TextMap&ref=main&per_page=100";
        public const string GenshinTextMapFileUrlTemplate =
            "https://gitlab.com/Dimbreath/animegamedata2/-/raw/main/{Path}?inline=false";
        public const string StarRailTextMapFileListUrl =
            "https://gitlab.com/api/v4/projects/Dimbreath%2Fturnbasedgamedata/repository/tree?path=TextMap&ref=main&per_page=100";
        public const string StarRailTextMapFileUrlTemplate =
            "https://gitlab.com/Dimbreath/turnbasedgamedata/-/raw/main/{Path}?inline=false";
        public const string StarRailLegacyTextMapUrlTemplate =
            "https://gitlab.com/Dimbreath/turnbasedgamedata/-/raw/main/TextMap/TextMap{Language}.json?inline=false";
        public const string ZenlessTextMapFileListUrl =
            "https://git.mero.moe/api/v1/repos/dimbreath/ZenlessData/contents/TextMap?ref=master";
        private const string LegacyZenlessTextMapFileListUrl = ZenlessTextMapFileListUrl + "&limit=100";
        public const string ZenlessTextMapFileUrlTemplate =
            "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/{Path}";
        public const string ZenlessLegacyTextMapUrlTemplate =
            "https://git.mero.moe/dimbreath/ZenlessData/raw/branch/master/TextMap/TextMap{Language}TemplateTb.json";

        public static bool SupportsLanguage(string gameName, string language)
        {
            if (gameName == "AzurPromilia")
                return language == "CHS" || language == "JP";
            if (gameName == "SilverPalace")
                return language == "CHS" || language == "EN" || language == "JP" || language == "KR";
            return !string.Equals(language, "CHT", StringComparison.OrdinalIgnoreCase) ||
                   HasBuiltInTraditionalChineseTextMap(gameName);
        }

        public static bool HasBuiltInTraditionalChineseTextMap(string gameName)
        {
            switch (gameName)
            {
                case "Genshin":
                case "StarRail":
                case "Zenless":
                case "Endfield":
                    return true;
                default:
                    return false;
            }
        }

        public static GameConfig LoadOrCreate(
            string configPath,
            Func<GameConfig> createDefault,
            Action<Exception> onReadError = null)
        {
            GameConfig config = null;
            if (File.Exists(configPath))
            {
                try
                {
                    config = JsonConvert.DeserializeObject<GameConfig>(File.ReadAllText(configPath));
                }
                catch (Exception ex)
                {
                    onReadError?.Invoke(ex);
                }
            }

            if (config != null)
            {
                return config;
            }

            config = createDefault();
            File.WriteAllText(configPath, JsonConvert.SerializeObject(config, Formatting.Indented));
            return config;
        }

        /// <summary>
        /// Replaces only known Dimbreath WutheringData URLs, preserving custom repositories.
        /// </summary>
        public static bool MigrateWutheringRepository(GameConfig config)
        {
            if (config == null) return false;

            bool changed = false;
            if (IsLegacyWutheringUrl(config.RepoUrl))
            {
                config.RepoUrl = WutheringRepoUrl;
                config.RepoType = "GitHubAtom";
                changed = true;
            }
            if (IsLegacyWutheringUrl(config.InputUrlTemplate))
            {
                config.InputUrlTemplate = WutheringTextMapUrlTemplate;
                changed = true;
            }
            if (IsLegacyWutheringUrl(config.OutputUrlTemplate))
            {
                config.OutputUrlTemplate = WutheringTextMapUrlTemplate;
                changed = true;
            }

            return changed;
        }

        public static bool MigrateEndfieldRepository(GameConfig config)
        {
            if (config == null) return false;

            bool changed = false;
            bool migrateLanguageMapping = false;
            if (string.Equals(config.RepoUrl, LegacyCepEndfieldRepoUrl, StringComparison.Ordinal) ||
                string.Equals(config.RepoUrl, LegacyXiaBeiEndfieldRepoUrl, StringComparison.Ordinal))
            {
                config.RepoUrl = EndfieldRepoUrl;
                config.RepoType = "GitHubAtom";
                changed = true;
            }
            if (MigrateEndfieldTextMapUrl(config.InputUrlTemplate, out bool remapInput))
            {
                config.InputUrlTemplate = EndfieldTextMapUrlTemplate;
                changed = true;
                migrateLanguageMapping |= remapInput;
            }
            if (MigrateEndfieldTextMapUrl(config.OutputUrlTemplate, out bool remapOutput))
            {
                config.OutputUrlTemplate = EndfieldTextMapUrlTemplate;
                changed = true;
                migrateLanguageMapping |= remapOutput;
            }

            if (migrateLanguageMapping)
            {
                config.LanguageMapping = CreateEndfieldLanguageMapping();
            }

            return changed;
        }

        public static bool MigrateStarRailRepository(GameConfig config)
        {
            if (!IsCompatibleCatalogMigration(
                    config,
                    StarRailLegacyTextMapUrlTemplate,
                    StarRailTextMapFileListUrl,
                    StarRailTextMapFileUrlTemplate))
            {
                return false;
            }

            bool changed = false;
            if (string.IsNullOrWhiteSpace(config.RepoType))
            {
                config.RepoType = "GitLab";
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(config.TextMapFileListUrl))
            {
                config.TextMapFileListUrl = StarRailTextMapFileListUrl;
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(config.TextMapFileUrlTemplate))
            {
                config.TextMapFileUrlTemplate = StarRailTextMapFileUrlTemplate;
                changed = true;
            }
            return changed;
        }

        public static bool MigrateZenlessRepository(GameConfig config)
        {
            if (!IsCompatibleCatalogMigration(
                    config,
                    ZenlessLegacyTextMapUrlTemplate,
                    ZenlessTextMapFileListUrl,
                    ZenlessTextMapFileUrlTemplate,
                    LegacyZenlessTextMapFileListUrl))
            {
                return false;
            }

            bool changed = false;
            if (string.IsNullOrWhiteSpace(config.RepoType))
            {
                config.RepoType = "ZenlessGitMero";
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(config.TextMapFileListUrl) ||
                string.Equals(config.TextMapFileListUrl, LegacyZenlessTextMapFileListUrl, StringComparison.Ordinal))
            {
                config.TextMapFileListUrl = ZenlessTextMapFileListUrl;
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(config.TextMapFileUrlTemplate))
            {
                config.TextMapFileUrlTemplate = ZenlessTextMapFileUrlTemplate;
                changed = true;
            }
            return changed;
        }

        private static bool IsCompatibleCatalogMigration(
            GameConfig config,
            string legacyDirectTemplate,
            string defaultFileListUrl,
            string defaultFileUrlTemplate,
            string legacyFileListUrl = null)
        {
            if (config == null)
            {
                return false;
            }

            bool hasDefaultInput = string.Equals(config.InputUrlTemplate, legacyDirectTemplate, StringComparison.Ordinal);
            bool hasDefaultOutput = string.Equals(config.OutputUrlTemplate, legacyDirectTemplate, StringComparison.Ordinal);
            if (!hasDefaultInput || !hasDefaultOutput)
            {
                return false;
            }

            bool hasCustomCatalog =
                (!string.IsNullOrWhiteSpace(config.TextMapFileListUrl) &&
                 !string.Equals(config.TextMapFileListUrl, defaultFileListUrl, StringComparison.Ordinal) &&
                 !string.Equals(config.TextMapFileListUrl, legacyFileListUrl, StringComparison.Ordinal)) ||
                (!string.IsNullOrWhiteSpace(config.TextMapFileUrlTemplate) &&
                 !string.Equals(config.TextMapFileUrlTemplate, defaultFileUrlTemplate, StringComparison.Ordinal));

            return !hasCustomCatalog;
        }

        /// <summary>
        /// Migrates repository URLs that are known to have moved for a specific game.
        /// Custom repository URLs are left untouched.
        /// </summary>
        public static bool MigrateKnownRepository(string gameName, GameConfig config)
        {
            switch (gameName)
            {
                case "StarRail":
                    return MigrateStarRailRepository(config);
                case "Zenless":
                    return MigrateZenlessRepository(config);
                case "Wuthering":
                    return MigrateWutheringRepository(config);
                case "SilverPalace":
                    return Common.SilverPalaceTextMapSource.Migrate(config);
                case "Endfield":
                    return MigrateEndfieldRepository(config);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Migrates a cached game configuration and immediately persists the replacement
        /// to the same cache file. Returns true only when the updated cache was saved.
        /// </summary>
        public static bool MigrateCachedRepository(
            string configPath,
            string gameName,
            GameConfig config,
            Action<Exception> onWriteError = null)
        {
            if (!MigrateKnownRepository(gameName, config))
            {
                return false;
            }

            try
            {
                File.WriteAllText(configPath, JsonConvert.SerializeObject(config, Formatting.Indented));
                return true;
            }
            catch (Exception ex)
            {
                onWriteError?.Invoke(ex);
                return false;
            }
        }

        public static Dictionary<string, string> CreateEndfieldLanguageMapping()
        {
            return new Dictionary<string, string>
            {
                ["CHS"] = "zh-CN",
                ["CHT"] = "zh-TW",
                ["EN"] = "en",
                ["JP"] = "ja",
                ["KR"] = "ko",
                ["FR"] = "fr",
                ["DE"] = "de",
                ["ES"] = "es-MX",
                ["PT"] = "pt-BR",
                ["RU"] = "ru",
                ["TH"] = "th",
                ["ID"] = "id",
                ["VI"] = "vi"
            };
        }

        public static Dictionary<string, string> CreateZenlessLanguageMapping()
        {
            return new Dictionary<string, string>
            {
                ["CHS"] = "",
                ["CHT"] = "_CHT",
                ["JP"] = "_JA",
                ["EN"] = "_EN",
                ["KR"] = "_KO",
                ["PT"] = "_PT",
                ["RU"] = "_RU",
                ["TH"] = "_TH",
                ["VI"] = "_VI",
                ["DE"] = "_DE",
                ["ES"] = "_ES",
                ["FR"] = "_FR",
                ["ID"] = "_ID"
            };
        }

        public static bool MigrateZenlessLanguageMapping(GameConfig config)
        {
            if (config == null) return false;

            if (config.LanguageMapping == null)
            {
                config.LanguageMapping = new Dictionary<string, string>();
            }

            bool changed = false;
            if (!config.LanguageMapping.TryGetValue("KR", out string korean) || korean == "_KR")
            {
                config.LanguageMapping["KR"] = "_KO";
                changed = true;
            }
            if (!config.LanguageMapping.TryGetValue("CHT", out string traditionalChinese) ||
                traditionalChinese != "_CHT")
            {
                config.LanguageMapping["CHT"] = "_CHT";
                changed = true;
            }

            return changed;
        }

        private static bool IsLegacyWutheringUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri)) return false;
            if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            const string repositoryPath = "/Dimbreath/WutheringData";
            return string.Equals(uri.AbsolutePath, repositoryPath, StringComparison.OrdinalIgnoreCase) ||
                   uri.AbsolutePath.StartsWith(repositoryPath + "/", StringComparison.OrdinalIgnoreCase);
        }

        private static bool MigrateEndfieldTextMapUrl(string url, out bool remapLanguageMapping)
        {
            const string root = "https://raw.githubusercontent.com/XiaBei-cy/EndfieldData/";
            const string file = "/i18n/I18nTextTable_{Language}.json";
            remapLanguageMapping = string.Equals(url, root + "master" + file, StringComparison.Ordinal) ||
                                   string.Equals(url, root + "refs/heads/master" + file, StringComparison.Ordinal);

            // The CEP parent and its assets repository use the same locale names.
            // Preserve the existing mapping, especially with mixed default/custom URLs.
            return remapLanguageMapping ||
                   string.Equals(url, LegacyCepEndfieldTextMapUrlTemplate, StringComparison.Ordinal);
        }
    }
}
