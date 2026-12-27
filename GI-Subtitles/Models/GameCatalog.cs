using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GI_Subtitles.Common;
using GI_Subtitles.Core.Storage;
using Newtonsoft.Json;

namespace GI_Subtitles.Models
{
    // Startup and Settings must agree on the folders, including custom games.
    internal static class GameCatalog
    {
        internal static List<GameMetadata> Load(string root)
        {
            string path = Path.Combine(root, "Games.json");
            List<GameMetadata> games;
            bool firstRun = false;
            try
            {
                games = JsonConvert.DeserializeObject<List<GameMetadata>>(File.ReadAllText(path));
                if (games == null || games.Count == 0 || games.Any(g => string.IsNullOrWhiteSpace(g?.Name)))
                    throw new InvalidDataException("Expected a nonempty list of named games.");
            }
            catch (FileNotFoundException)
            {
                firstRun = true;
                games = new List<GameMetadata>
                {
                    new GameMetadata { Name = "Genshin", DisplayNames = new Dictionary<string, string>{{"zh-CN","原神"},{"en-US","Genshin Impact"},{"ja-JP","原神"}} },
                    new GameMetadata { Name = "StarRail", DisplayNames = new Dictionary<string, string>{{"zh-CN","崩坏：星穹铁道"},{"en-US","Honkai: Star Rail"},{"ja-JP","崩壊：スターレイル"}} },
                    new GameMetadata { Name = "Zenless", DisplayNames = new Dictionary<string, string>{{"zh-CN","绝区零"},{"en-US","Zenless Zone Zero"},{"ja-JP","ゼンレスゾーンゼロ"}} },
                    new GameMetadata { Name = "Wuthering", DisplayNames = new Dictionary<string, string>{{"zh-CN","鸣潮"},{"en-US","Wuthering Waves"},{"ja-JP","鳴潮"}} },
                    new GameMetadata { Name = "Endfield", DisplayNames = new Dictionary<string, string>{{"zh-CN","明日方舟：终末地"},{"en-US","Arknights: Endfield"},{"ja-JP","アークナイツ：エンドフィール"}} },
                    new GameMetadata { Name = "BH3", DisplayNames = new Dictionary<string, string>{{"zh-CN","崩坏3"},{"en-US","Honkai Impact 3rd"},{"ja-JP","崩壊3rd"}} }
                };
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidDataException)
            {
                throw new InvalidDataException($"Cannot read {path}. {ex.Message}", ex);
            }

            // Preserve user-edited lists. Bundled additions only affect the runtime list.
            StoryTextMapSource.AddMissingGames(games);
            try { StoragePaths.CheckNames(games.Select(g => g.Name)); }
            catch (InvalidDataException ex) { throw new InvalidDataException($"{path} - {ex.Message}", ex); }
            if (firstRun)
                File.WriteAllText(path, JsonConvert.SerializeObject(games, Formatting.Indented));
            return games;
        }

        internal static string[] Directories(IEnumerable<GameMetadata> games, string selected)
        {
            return games.Select(g => g.Name).Concat(new[] { selected })
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
}
