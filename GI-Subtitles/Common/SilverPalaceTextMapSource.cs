using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GI_Subtitles.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GI_Subtitles.Common
{
    // One instance per download operation, so selected languages share one revision.
    public sealed class SilverPalaceTextMapSource
    {
        private const string Api = "https://api.github.com/repos/alt3ri/SilverPalace_Data";
        private const string Raw = "https://raw.githubusercontent.com/alt3ri/SilverPalace_Data/";
        private static readonly Regex FileName = new Regex(
            @"^(c_scenario(?:_chapter[0-9]+)?)_(zh|en|ja|ko)\.json\z", RegexOptions.CultureInvariant);
        private static readonly Dictionary<string, string> Locales = new Dictionary<string, string>
        {
            ["CHS"] = "zh", ["EN"] = "en", ["JP"] = "ja", ["KR"] = "ko"
        };

        // These IDs identify different dialogue in two chapters. Use the same rule
        // for every locale, even when only one chapter has a translation.
        private static readonly HashSet<long> ChapterScopedIds = new HashSet<long>
        {
            550060001, 550001001, 550007001, 550046001, 571000001
        };

        private string revision;
        private string[] chapters;

        public static GameConfig CreateConfig() => new GameConfig
        {
            RepoType = "GitHubAtom",
            RepoUrl = "https://github.com/alt3ri/SilverPalace_Data/commits/main.atom",
            InputUrlTemplate = Raw + "main/BinData/c_scenario_{Language}.json",
            OutputUrlTemplate = Raw + "main/BinData/c_scenario_{Language}.json",
            LanguageMapping = new Dictionary<string, string>(Locales)
        };

        public static bool IsBuiltIn(Uri uri, string language) =>
            Locales.TryGetValue(language, out var locale) &&
            uri.AbsoluteUri == Raw + "main/BinData/c_scenario_" + locale + ".json";

        public static bool Migrate(GameConfig config)
        {
            const string oldFeed = "https://github.com/mc-ctrl/SilverPalaceWiki/commits/main.atom";
            const string oldTable = "https://raw.githubusercontent.com/mc-ctrl/SilverPalaceWiki/main/WikiOutput/commissions_dialogues.json";
            if (config == null || !string.IsNullOrWhiteSpace(config.TextMapFileListUrl) ||
                !string.IsNullOrWhiteSpace(config.TextMapFileUrlTemplate))
                return false;

            var defaults = CreateConfig();
            bool changed = false;
            if (config.RepoUrl == oldFeed)
            {
                config.RepoUrl = defaults.RepoUrl;
                config.RepoType = defaults.RepoType;
                changed = true;
            }
            if (config.InputUrlTemplate == oldTable || config.OutputUrlTemplate == oldTable)
            {
                if (config.InputUrlTemplate == oldTable)
                    config.InputUrlTemplate = defaults.InputUrlTemplate;
                if (config.OutputUrlTemplate == oldTable)
                    config.OutputUrlTemplate = defaults.OutputUrlTemplate;
                if (config.LanguageMapping == null)
                    config.LanguageMapping = new Dictionary<string, string>();
                foreach (var pair in Locales)
                    if (!config.LanguageMapping.ContainsKey(pair.Key))
                        config.LanguageMapping.Add(pair.Key, pair.Value);
                changed = true;
            }
            return changed;
        }

        // A recursive tree is truncated before all the scenario files. Read only
        // BinData, keeping just the few scenario paths out of ~87,000 entries.
        public static string[] ReadChapters(TextReader input)
        {
            var groups = Locales.Values.ToDictionary(locale => locale, locale => new HashSet<string>());
            bool? truncated = null;
            using (var reader = new JsonTextReader(input))
            {
                while (reader.Read())
                {
                    if (reader.Depth == 1 && reader.TokenType == JsonToken.PropertyName &&
                        (string)reader.Value == "truncated")
                        truncated = reader.ReadAsBoolean();
                    else if (reader.Depth == 2 && reader.TokenType == JsonToken.StartObject &&
                             reader.Path.StartsWith("tree[", StringComparison.Ordinal))
                    {
                        var item = JObject.Load(reader);
                        if ((string)item["type"] != "blob") continue;
                        var match = FileName.Match((string)item["path"] ?? "");
                        if (match.Success && !groups[match.Groups[2].Value].Add(match.Groups[1].Value))
                            throw new InvalidDataException("SilverPalace: duplicate scenario file.");
                    }
                }
            }
            var bases = groups["zh"];
            if (truncated != false || !bases.Contains("c_scenario") || bases.Count < 2 ||
                groups.Values.Any(group => !bases.SetEquals(group)))
                throw new InvalidDataException("SilverPalace: incomplete or inconsistent chapter lists.");
            return bases.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        public static int MergeChapter(Dictionary<string, string> map, string chapter, JArray rows)
        {
            int skipped = 0;
            foreach (var token in rows)
            {
                if (!(token is JObject row) || row["ID"]?.Type != JTokenType.Integer)
                    throw new InvalidDataException($"SilverPalace: invalid ID in {chapter}.");
                long id = (long)row["ID"];
                // The upstream exports unused slots as objects containing just ID.
                if (row.Count == 1)
                {
                    skipped++;
                    continue;
                }
                if (row["TransInfo"]?.Type != JTokenType.String)
                    throw new InvalidDataException($"SilverPalace: invalid TransInfo at {chapter}/{id}.");
                string value = (string)row["TransInfo"];
                if (string.IsNullOrWhiteSpace(value))
                {
                    skipped++;
                    continue;
                }
                string key = ChapterScopedIds.Contains(id) ? $"{chapter}:{id}" : id.ToString();
                if (map.TryGetValue(key, out var previous) && previous != value)
                    throw new InvalidDataException($"SilverPalace: conflicting ID {key} in {chapter}.");
                map[key] = value;
            }
            if (skipped == rows.Count)
                throw new InvalidDataException($"SilverPalace: no usable dialogue in {chapter}.");
            return skipped;
        }

        private static async Task<T> ReadAsync<T>(HttpClient client, string url, Func<TextReader, T> parse)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using (var response = await client.GetAsync(url).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var reader = new StreamReader(stream))
                            return parse(reader);
                    }
                }
                catch (Exception ex) when (attempt < 3 && (ex is HttpRequestException || ex is TaskCanceledException))
                {
                    await Task.Delay(attempt * 1000).ConfigureAwait(false);
                }
            }
        }

        public async Task DownloadAsync(HttpClient client, string language, string destination, IProgress<string> progress,
            Action beforeWrite = null)
        {
            if (chapters == null)
            {
                revision = await ReadAsync(client, Api + "/commits/main",
                    input => (string)JObject.Parse(input.ReadToEnd())["sha"]).ConfigureAwait(false);
                if (revision == null || !Regex.IsMatch(revision, @"^[a-f0-9]{40}\z"))
                    throw new InvalidDataException("Invalid SilverPalace revision.");
                chapters = await ReadAsync(client, $"{Api}/git/trees/{revision}:BinData", ReadChapters)
                    .ConfigureAwait(false);
            }

            var map = new Dictionary<string, string>();
            int skipped = 0;
            for (int i = 0; i < chapters.Length; i++)
            {
                string chapter = chapters[i];
                progress?.Report($"SilverPalace {language} ({i + 1}/{chapters.Length})");
                string url = $"{Raw}{revision}/BinData/{chapter}_{Locales[language]}.json";
                var rows = await ReadAsync(client, url, input =>
                {
                    using (var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None })
                    {
                        var array = JArray.Load(reader, new JsonLoadSettings
                        {
                            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                        });
                        if (reader.Read()) throw new InvalidDataException($"Unexpected content after {chapter}.");
                        return array;
                    }
                }).ConfigureAwait(false);
                skipped += MergeChapter(map, chapter, rows);
            }
            Logger.Log.Info($"SilverPalace {revision} {language}: {map.Count} texts, {skipped} empty slots.");
            beforeWrite?.Invoke();
            File.WriteAllText(destination, JsonConvert.SerializeObject(map));
        }
    }
}
