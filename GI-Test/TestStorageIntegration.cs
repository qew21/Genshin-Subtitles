using System.IO;
using System.Linq;
using GI_Subtitles.Models;
using GI_Subtitles.Services.Audio;
using GI_Subtitles.Services.Translation;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static GI_Test.TestGameDataStorage;

namespace GI_Test
{
    [TestClass]
    public class TestStorageIntegration
    {
        [TestMethod]
        public void LanguagePackDirectoryTracksCompletedMovesAndRejectsPendingStorage()
        {
            using (var paths = new TestFolders())
            {
                var storage = paths.Open();
                Assert.AreEqual(paths.GamePath, storage.ResolveGameDirectory(Game));
                foreach (string root in new[] { paths.First, paths.Second, paths.Local })
                {
                    storage.Schedule(Games, root);
                    Assert.Throws<IOException>(() => storage.ResolveGameDirectory(Game));
                    storage = paths.RestartAndResume();
                    Assert.AreEqual(Path.Combine(root, Game), storage.ResolveGameDirectory(Game));
                    Assert.AreEqual(paths.GamePath, SettingsWindow.EnsureLanguagePackFolder(paths.Local, Game));
                }
            }
        }

        [TestMethod]
        public void StartupPreservesCustomCatalogAndAutomaticallyMovesNewGamesToTheChosenLocation()
        {
            using (var paths = new TestFolders())
            {
                string catalog = Path.Combine(paths.Local, "Games.json");
                const string entry = "{\"Name\":\"CustomGame\",\"DisplayNames\":{\"zh-CN\":\"自定义游戏\"},\"Extra\":42}";
                string initial = "[\n  " + entry + "\n]";
                File.WriteAllText(catalog, initial);
                Write(paths.Local, "CustomGame", Pack, "custom pack");

                var games = GameCatalog.Load(paths.Local);
                Assert.AreEqual("自定义游戏", games.Single(g => g.Name == "CustomGame").DisplayNames["zh-CN"]);
                // The selected game may already be absent from the edited list.
                var directories = GameCatalog.Directories(games, Game);
                paths.Open().Schedule(directories, paths.First);
                paths.RestartAndResume();
                AssertMapping(paths.Local, paths.First, Game);
                AssertMapping(paths.Local, paths.First, "CustomGame");
                Assert.AreEqual("custom pack", Read(paths.First, "CustomGame"));
                Assert.AreEqual(initial, File.ReadAllText(catalog));
                Assert.IsFalse(File.Exists(Path.Combine(paths.First, "Games.json")));

                string updated = "[" + entry + ",{\"Name\":\"AddedGame\"},{\"Name\":\"FreshGame\"}]";
                File.WriteAllText(catalog, updated);
                Write(paths.Local, "AddedGame", Pack, "already installed");
                var startup = paths.Open();
                var expanded = GameCatalog.Directories(GameCatalog.Load(startup.DefaultLocation), "AddedGame");
                Assert.AreEqual(1, expanded.Count(name => name == "AddedGame"));
                Assert.IsTrue(startup.PrepareNewGames(expanded));
                startup = paths.RestartAndResume();
                Assert.AreEqual(paths.First, startup.Location);
                Assert.IsFalse(startup.PrepareNewGames(expanded));
                AssertMapping(paths.Local, paths.First, "AddedGame");
                AssertMapping(paths.Local, paths.First, "FreshGame");
                Assert.AreEqual("already installed", Read(paths.First, "AddedGame"));
                Write(paths.Local, "FreshGame", Pack, "first download");
                Assert.AreEqual("first download", Read(paths.First, "FreshGame"));
                Assert.AreEqual(updated, File.ReadAllText(catalog));
            }
        }

        [TestMethod]
        public void LanguagePackBatchPublishesBothOutputsAndMediumMapsThroughTheSelectedGameJunction()
        {
            using (var paths = new TestFolders())
            {
                const string otherGame = "StarRail";
                Write(paths.Local, otherGame, Pack, "other game");
                paths.Open().Schedule(new[] { Game, otherGame }, paths.First);
                paths.RestartAndResume();
                AssertMapping(paths.Local, paths.First, Game);
                AssertMapping(paths.Local, paths.First, otherGame);

                var maps = new[]
                {
                    (Name: Pack, Text: "{\"1\":\"欢迎来到冒险家协会。\"}"),
                    (Name: "TextMapEN.json", Text: "{\"1\":\"Welcome to the Guild.\"}"),
                    (Name: "TextMapJP.json", Text: "{\"1\":\"冒険者協会へようこそ。\"}"),
                    (Name: "TextMap_MediumCHS.json", Text: "{\"2\":\"旅行者\"}"),
                    (Name: "TextMap_MediumEN.json", Text: "{\"2\":\"Traveler\"}"),
                    (Name: "TextMap_MediumJP.json", Text: "{\"2\":\"旅人\"}")
                };
                using (var batch = new SettingsWindow.LanguagePackBatch(paths.Local, Game, new GameConfig(),
                    (true, "CHS", true), (true, "EN", false), (true, "JP", false)))
                {
                    Assert.AreEqual(paths.GamePath, batch.Folder);
                    foreach (var map in maps)
                        File.WriteAllText(batch.StagingPath(Path.Combine(batch.Folder, map.Name)), map.Text);

                    // Changing the applied game during the download must not redirect the batch.
                    batch.Install(new SettingsWindow.MatchSelection(otherGame, "CHS", "EN", null, paths.Local));
                }

                foreach (var map in maps)
                    Assert.AreEqual(map.Text, File.ReadAllText(Path.Combine(paths.First, Game, map.Name)));
                Assert.AreEqual("other game", Read(paths.First, otherGame));
                Assert.HasCount(1, Directory.GetFiles(Path.Combine(paths.First, otherGame)));
                var selected = new SettingsWindow.MatchSelection(Game, "CHS", "EN", "JP", paths.Local);
                Assert.IsTrue(selected.FilesExist());
                Assert.AreEqual("Welcome to the Guild.\n冒険者協会へようこそ。", selected.Load(true).Content["欢迎来到冒险家协会。"]);
                Assert.IsTrue(File.Exists(Path.Combine(paths.First, Game, "TextMapCHS_TextMapEN_TextMapJP.json")));
            }
        }

        [TestMethod]
        public void MissingStoreMarkerBlocksStagedInstallAndReadsWithoutDeletingReplacementFiles()
        {
            using (var paths = new TestFolders())
            {
                const string english = "TextMapEN.json";
                const string medium = "TextMap_MediumEN.json";
                const string installed = "{\"1\":\"Hello, Traveler\"}";
                const string incoming = "{\"1\":\"Updated greeting\"}";
                const string unrelated = "{\"1\":\"Another store's download\"}";
                Write(paths.Local, Game, english, installed);
                Write(paths.Local, Game, medium, installed);
                Write(paths.Local, Game, "TextMap_MediumCHS.json", Original);
                paths.Open().Schedule(Games, paths.First);
                paths.RestartAndResume();
                AssertMapping(paths.Local, paths.First, Game);

                var selected = new SettingsWindow.MatchSelection(Game, "CHS", "EN", null, paths.Local);
                var lookup = new TextSearchLookup(paths.Local);
                Assert.IsTrue(selected.FilesExist());
                lookup.LoadMatcher(Game, "CHS", "EN");
                Assert.IsTrue(lookup.TryGetCachedMatcher(Game, "CHS", "EN", out _));

                string[] staged;
                using (var batch = new SettingsWindow.LanguagePackBatch(paths.Local, Game, new GameConfig(),
                    (false, "CHS", true), (true, "EN", false)))
                {
                    staged = new[] { english, medium }
                        .Select(name => batch.StagingPath(Path.Combine(batch.Folder, name))).ToArray();
                    foreach (string file in staged) File.WriteAllText(file, incoming);

                    // Keep valid maps, cache stamps and even the same temporary names.
                    // Only the missing store identity distinguishes the replacement drive.
                    Directory.Move(paths.First, paths.Second);
                    ReplaceGameFiles(paths, Pack, english, medium, "TextMap_MediumCHS.json", "TextMapCHS_TextMapEN.json");
                    Assert.Throws<IOException>(() => paths.Open().ResolveGameDirectory(Game));
                    foreach (string file in staged) File.WriteAllText(file, unrelated);
                    Assert.Throws<IOException>(() => batch.Install(selected));
                }

                foreach (string file in staged)
                {
                    Assert.AreEqual(unrelated, File.ReadAllText(file));
                    Assert.AreEqual(incoming, File.ReadAllText(Path.Combine(paths.Second, Game, Path.GetFileName(file))));
                }
                foreach (string name in new[] { english, medium })
                    Assert.AreEqual(installed, File.ReadAllText(Path.Combine(paths.First, Game, name)));
                Assert.Throws<IOException>(() => selected.Load(true));
                Assert.Throws<IOException>(() => lookup.TryGetCachedMatcher(Game, "CHS", "EN", out _));
                Assert.Throws<IOException>(() => lookup.LoadMatcher(Game, "CHS", "EN"));
            }
        }

        [TestMethod]
        public void SearchUsesTheMovedMapsAndRejectsReplacementFilesEvenWithAWarmCache()
        {
            using (var paths = new TestFolders())
            {
                const string english = "TextMapEN.json";
                const string pair = "TextMapCHS_TextMapEN.json";
                Write(paths.Local, Game, Pack, "{\"1\":\"欢迎来到冒险家协会。\"}");
                Write(paths.Local, Game, english, "{\"1\":\"Welcome to the Adventurers' Guild.\"}");
                paths.Open().Schedule(Games, paths.First);
                paths.RestartAndResume();

                var lookup = new TextSearchLookup(paths.Local);
                var matcher = lookup.LoadMatcher(Game, "CHS", "EN");
                var matches = matcher.FindDialogueMatches("Welcome to", 50, out _);
                Assert.HasCount(1, matches);
                Assert.AreEqual("欢迎来到冒险家协会。", matches[0].Key);
                Assert.IsTrue(File.Exists(Path.Combine(paths.First, Game, pair)));
                Assert.IsTrue(lookup.TryGetCachedMatcher(Game, "CHS", "EN", out var cached));
                Assert.AreSame(matcher, cached);

                Directory.Move(paths.First, paths.Second);
                Assert.Throws<IOException>(() => lookup.TryGetCachedMatcher(Game, "CHS", "EN", out _));
                Assert.IsFalse(Directory.Exists(paths.First));
                ReplaceGameFiles(paths, Pack, english, pair);
                Assert.Throws<IOException>(() => lookup.LoadMatcher(Game, "CHS", "EN"));
                Assert.Throws<IOException>(() => lookup.TryGetCachedMatcher(Game, "CHS", "EN", out _));
                Assert.Throws<IOException>(() => new TextSearchLookup(paths.Local).LoadMatcher(Game, "CHS", "EN"));

                paths.Open().Reconnect(paths.Second);
                paths.RestartAndResume();
                var reconnected = lookup.LoadMatcher(Game, "CHS", "EN");
                Assert.HasCount(1, reconnected.FindDialogueMatches("Welcome to", 50, out _));
            }
        }

        [TestMethod]
        public void VoiceResolverUsesOriginalPathsAndRefusesAnUnrelatedReplacementStore()
        {
            using (var paths = new TestFolders())
            {
                const string id = "0123456789abcdef0123456789abcdef";
                const string mapping = "md5_mapping.json";
                const string voice = "audio/voice.wav";
                Write(paths.Local, Game, mapping, "{\"" + id + "\":\"" + Game + "/" + voice + "\"}");
                Write(paths.Local, Game, voice, "original voice");
                paths.Open().Schedule(Games, paths.First);
                paths.RestartAndResume();

                var resolver = new LocalVoiceFileResolver(paths.Local, Game);
                Assert.IsTrue(resolver.TryResolve(id, out var path));
                Assert.AreEqual(Path.Combine(paths.GamePath, "audio", "voice.wav"), path);
                Assert.AreEqual("original voice", File.ReadAllText(path));
                Assert.AreEqual("original voice", File.ReadAllText(Path.Combine(paths.First, Game, voice)));

                Directory.Move(paths.First, paths.Second);
                Assert.IsFalse(resolver.TryResolve(id, out _));
                Assert.IsFalse(Directory.Exists(paths.First));
                ReplaceGameFiles(paths, mapping);
                Write(paths.First, Game, voice, "unrelated voice");
                Assert.IsFalse(resolver.TryResolve(id, out var rejected));
                Assert.IsNull(rejected);
                Assert.IsFalse(new LocalVoiceFileResolver(paths.Local, Game).TryResolve(id, out _));

                paths.Open().Reconnect(paths.Second);
                paths.RestartAndResume();
                Assert.IsTrue(resolver.TryResolve(id, out var restored));
                Assert.AreEqual("original voice", File.ReadAllText(restored));
            }
        }

        private static void ReplaceGameFiles(TestFolders paths, params string[] names)
        {
            // Recreate valid files, including their cache stamps, at the old
            // location. Only the actual store retains the identity marker.
            Directory.CreateDirectory(Path.Combine(paths.First, Game));
            foreach (string name in names)
            {
                string source = Path.Combine(paths.Second, Game, name);
                string replacement = Path.Combine(paths.First, Game, name);
                File.Copy(source, replacement);
                File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(source));
            }
        }
    }
}
