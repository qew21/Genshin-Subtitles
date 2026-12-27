using System.IO;
using System.Linq;
using GI_Subtitles.Models;
using GI_Subtitles.Services.Audio;
using GI_Subtitles.Services.Translation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static GI_Test.TestGameDataStorage;

namespace GI_Test
{
    [TestClass]
    public class TestStorageIntegration
    {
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
