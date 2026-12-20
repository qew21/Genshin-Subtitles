using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GI_Subtitles.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GI_Subtitles.Common
{
    public static class StoryTextMapSource
    {
        public static void AddMissingGames(List<GameMetadata> games)
        {
            AddGame(games, "SilverPalace", "白银之城", "Silver Palace", "白銀の城");
            AddGame(games, "AzurPromilia", "蓝色星原：旅谣", "Azur Promilia", "アズールプロミリア");
        }

        private static void AddGame(List<GameMetadata> games, string name, string zh, string en, string ja)
        {
            if (!games.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                games.Add(new GameMetadata
                {
                    Name = name,
                    DisplayNames = new Dictionary<string, string>
                    {
                        ["zh-CN"] = zh, ["en-US"] = en, ["ja-JP"] = ja
                    }
                });
            }
        }

        public static GameConfig CreateConfig(string game)
        {
            string repo;
            string path;
            var config = new GameConfig { RepoType = "GitHubAtom" };
            switch (game)
            {
                case "SilverPalace":
                    return SilverPalaceTextMapSource.CreateConfig();
                case "AzurPromilia":
                    repo = "X-Zero-L/AzurPromiliaData";
                    path = "{Language}/tables/story_text.json";
                    config.LanguageMapping["CHS"] = "CN";
                    break;
                default:
                    throw new ArgumentException("Unknown story source: " + game);
            }

            config.RepoUrl = $"https://github.com/{repo}/commits/main.atom";
            config.InputUrlTemplate = config.OutputUrlTemplate =
                $"https://raw.githubusercontent.com/{repo}/main/{path}";
            return config;
        }

        public static JObject ReadTable(string path)
        {
            using (var file = File.OpenText(path))
            using (var reader = new JsonTextReader(file) { DateParseHandling = DateParseHandling.None })
            {
                var data = JObject.Load(reader, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                });
                if (reader.Read())
                    throw new InvalidDataException("Unexpected content after story table.");
                return data;
            }
        }

        public static Dictionary<string, string> Extract(JObject data, string game, string language)
        {
            if (!(data["texts"] is JObject texts))
                throw new InvalidDataException($"{game}: missing texts object.");

            // User-configured URLs can still point at a Wiki-format dialogue table.
            bool silver = game == "SilverPalace";
            if ((!silver && game != "AzurPromilia") || !GameConfigStore.SupportsLanguage(game, language))
                throw new InvalidDataException($"Unsupported story pack: {game}/{language}");

            string locale;
            if (silver)
            {
                if (data["stats"]?["total_texts"]?.Type != JTokenType.Integer ||
                    (int)data["stats"]["total_texts"] != texts.Count)
                    throw new InvalidDataException("SilverPalace: dialogue count mismatch.");

                locale = new Dictionary<string, string>
                {
                    ["CHS"] = "zh", ["EN"] = "en", ["JP"] = "ja", ["KR"] = "ko"
                }[language];
            }
            else
            {
                locale = language == "CHS" ? "zh-CN" : "ja-JP";
                if ((string)data["name"] != "story_text" || !(texts[locale] is JObject table))
                    throw new InvalidDataException($"AzurPromilia: missing story_text for {locale}.");
                texts = table;
            }

            var result = new Dictionary<string, string>();
            foreach (var entry in texts.Properties())
            {
                JToken value = silver ? (entry.Value as JObject)?[locale] : entry.Value;
                if (string.IsNullOrWhiteSpace(entry.Name) || value?.Type != JTokenType.String)
                    throw new InvalidDataException($"{game}: invalid {locale} text at {entry.Name}.");
                // Azur Promilia reserves empty slots for unused choices.
                if (!string.IsNullOrWhiteSpace((string)value))
                    result.Add(entry.Name, (string)value);
            }
            if (result.Count == 0)
                throw new InvalidDataException($"{game}: no dialogue for {locale}.");
            return result;
        }
    }
}
