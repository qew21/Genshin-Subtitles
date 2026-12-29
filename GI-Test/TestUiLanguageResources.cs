using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GI_Subtitles.Common;
using GI_Subtitles.Models;
using GI_Subtitles.Views;
using GI_Subtitles.Core.Screen;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GI_Subtitles.Core.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestUiLanguageResources
    {
        private const string DownloadedMap = "{\"1\":\"new\"}";

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void IncompatibleLanguageIdsLeaveInstalledPairAndCacheIntact(bool updateBoth)
        {
            WithPackBatch("StarRail", batch =>
            {
                string input = Path.Combine(batch.Folder, "TextMapCHS.json");
                string output = Path.Combine(batch.Folder, "TextMapEN.json");
                string cache = Path.Combine(batch.Folder, "TextMapCHS_TextMapEN.json");
                File.WriteAllText(input, "{\"1\":\"你好\"}");
                File.WriteAllText(output, "{\"1\":\"Hello\"}");
                File.WriteAllText(cache, "cached");
                if (updateBoth) File.WriteAllText(batch.StagingPath(input), "{\"1\":\"新文本\"}");
                File.WriteAllText(batch.StagingPath(output), "{\"2\":\"Hello\"}");
                var current = new SettingsWindow.MatchSelection("StarRail", "CHS", "EN", null,
                    Path.GetDirectoryName(batch.Folder));
                Assert.ThrowsExactly<InvalidDataException>(() => batch.Install(updateBoth ? null : current));
                Assert.AreEqual("{\"1\":\"你好\"}", File.ReadAllText(input));
                Assert.AreEqual("{\"1\":\"Hello\"}", File.ReadAllText(output));
                Assert.AreEqual("cached", File.ReadAllText(cache));

                File.WriteAllText(batch.StagingPath(output), "{\"2\":\"unrelated\",\"1\":\"Hi\"}");
                batch.Install(current);
                StringAssert.Contains(File.ReadAllText(output), "Hi");
                Assert.IsFalse(File.Exists(cache));
            }, updateBoth ? new[] { "CHS", "EN" } : new[] { "EN" });
        }

        [TestMethod]
        [DataRow("{}")]
        [DataRow("[]")]
        [DataRow("{\"1\":\" \"}")]
        public void EmptySecondPackCannotReplaceInstalledLanguages(string empty)
        {
            WithPackBatch("StarRail", batch =>
            {
                foreach (var file in batch.Files)
                {
                    File.WriteAllText(file.Path, "old");
                    File.WriteAllText(batch.StagingPath(file.Path), file.Language == "EN" ? empty : DownloadedMap);
                }
                Assert.ThrowsExactly<InvalidDataException>(() => batch.Install());
                foreach (var file in batch.Files) Assert.AreEqual("old", File.ReadAllText(file.Path));
            }, "CHS", "EN");
        }

        [TestMethod]
        [DataRow("StarRail", "KR", false, 0, "{}")]
        [DataRow("StarRail", "KR", false, 1, "[]")]
        [DataRow("StarRail", "KR", false, 1, "{\"2\":\"ok\",\"2\":\"\"}")]
        [DataRow("Genshin", "EN", true, 1, "[{\"Id\":\"2\",\"Content\":\"ok\"},{\"Id\":\"2\",\"Content\":\"\"}]")]
        [DataRow("Genshin", "EN", false, 1, "{\"2\":\" \"}")]
        [DataRow("Genshin", "EN", true, 0, "[]")]
        [DataRow("Genshin", "EN", true, 1, "[{\"Id\":\"2\",\"Content\":\"\"}]")]
        public void EmptyRequiredShardPreservesInstalledPackAndCacheUntilRetry(
            string game, string language, bool medium, int emptyIndex, string empty)
        {
            WithPackBatch(game, batch =>
            {
                string input = batch.Files[0].Path;
                string output = batch.Files[1].Path;
                string cache = Path.Combine(batch.Folder, $"TextMapCHS_TextMap{language}.json");
                var paths = new List<string> { input, output };
                if (game == "Genshin")
                {
                    paths.Add(VoiceContentHelper.GetGenshinMediumFilePath(input));
                    paths.Add(VoiceContentHelper.GetGenshinMediumFilePath(output));
                }
                const string installed = "{\"1\":\"old1\",\"2\":\"old2\"}";
                foreach (string path in paths)
                {
                    File.WriteAllText(path, installed);
                    File.WriteAllText(batch.StagingPath(path), DownloadedMap);
                }
                File.WriteAllText(cache, "cached");
                string target = medium ? VoiceContentHelper.GetGenshinMediumFilePath(output) : output;
                string primary = batch.StagingPath(target);
                string[] parts = { primary, primary + ".part1" };
                File.WriteAllText(parts[1], "{\"2\":\"added\"}");
                File.WriteAllText(parts[emptyIndex], empty);
                Action publish = () =>
                {
                    TextMapNormalizer.MergeIdContentArrayFiles(primary, new[] { parts[1] });
                    batch.Install();
                };
                var failure = Assert.ThrowsExactly<InvalidDataException>(publish);
                StringAssert.Contains(failure.Message, Path.GetFileName(parts[emptyIndex]));
                foreach (string path in paths) Assert.AreEqual(installed, File.ReadAllText(path));
                Assert.AreEqual("cached", File.ReadAllText(cache));
                Assert.IsFalse(File.Exists(primary + ".normalized"));

                File.WriteAllText(parts[emptyIndex], emptyIndex == 0 ? DownloadedMap : "{\"2\":\"added\"}");
                publish();
                StringAssert.Contains(File.ReadAllText(target), "added");
                Assert.IsFalse(File.Exists(cache));
            }, "CHS", language);
        }

        [TestMethod]
        public void WutheringAllowsEmptyPatchesButRequiresThePrimaryTable()
        {
            WithPackBatch("Wuthering", batch =>
            {
                string output = batch.Files.Single().Path;
                string staged = batch.StagingPath(output);
                string patch = staged + ".part1";
                File.WriteAllText(staged, "{}");
                File.WriteAllText(patch, DownloadedMap);
                Assert.ThrowsExactly<InvalidDataException>(() =>
                    TextMapNormalizer.MergeIdContentArrayFiles(staged, new[] { patch }, allowEmptyPatches: true));
                Assert.AreEqual("{}", File.ReadAllText(staged));

                File.WriteAllText(staged, DownloadedMap);
                File.WriteAllText(patch, "{\"1\":\"\"}");
                Assert.ThrowsExactly<InvalidDataException>(() =>
                    TextMapNormalizer.MergeIdContentArrayFiles(staged, new[] { patch }, allowEmptyPatches: true));
                Assert.AreEqual(DownloadedMap, File.ReadAllText(staged));
                File.WriteAllText(patch, "[]");
                TextMapNormalizer.MergeIdContentArrayFiles(staged, new[] { patch }, allowEmptyPatches: true);
                batch.Install();
                Assert.AreEqual(DownloadedMap, File.ReadAllText(output));
            }, "EN");
        }

        [TestMethod]
        public void SearchAndDualOutputNeverShareTheSameLanguageFile()
        {
            WithPackBatch("StarRail", batch =>
            {
                string root = Path.GetDirectoryName(batch.Folder);
                File.WriteAllText(Path.Combine(batch.Folder, "TextMapCHS.json"), "{\"1\":\"你好\"}");
                File.WriteAllText(Path.Combine(batch.Folder, "TextMapEN.json"), "{\"1\":\"Hello\"}");
                File.WriteAllText(Path.Combine(batch.Folder, "TextMapJP.json"), "{\"1\":\"こんにちは\"}");
                var search = new GI_Subtitles.Services.Translation.TextSearchLookup(root);
                search.LoadMatcher("StarRail", "EN", "JP");
                string path = Path.Combine(batch.Folder, "TextMapEN_TextMapJP.json");
                string original = File.ReadAllText(path);
                var selection = new SettingsWindow.MatchSelection("StarRail", "CHS", "EN", "JP", root);
                Assert.AreEqual("Hello\nこんにちは", selection.Load(true).Content["你好"]);
                Assert.AreEqual(original, File.ReadAllText(path));
                Assert.IsTrue(selection.Load(false).LoadedFromMatcherCache);
            }, "EN");
        }

        [TestMethod]
        public void LegacyDualOutputNeedsSharedIdsAndStackedText()
        {
            WithPackBatch("StarRail", batch =>
            {
                var selection = new SettingsWindow.MatchSelection("StarRail", "CHS", "EN", "JP", Path.GetDirectoryName(batch.Folder));
                File.WriteAllText(Path.Combine(batch.Folder, "TextMapCHS.json"), "{\"1\":\"你好\"}");
                string legacy = Path.Combine(batch.Folder, "TextMapEN_TextMapJP.json");
                File.WriteAllText(legacy, "{\"Hello\":\"こんにちは\"}");
                Assert.ThrowsExactly<InvalidDataException>(() => selection.Load(true));
                File.WriteAllText(legacy, "{\"1\":\"Hello\\nこんにちは\"}");
                Assert.AreEqual("Hello\nこんにちは", selection.Load(true).Content["你好"]);
            }, "EN");
        }

        [TestMethod]
        [DataRow("zh-CN")]
        [DataRow("en-US")]
        [DataRow("ja-JP")]
        public void CompiledLanguageDictionary_ContainsPreviewResources(string culture) => Sta(() =>
        {
            var host = new UserControl(); // initialize WPF pack resources on this STA
            ResourceDictionary dictionary = UiLanguageResources.Load(culture);
            Assert.IsFalse(string.IsNullOrWhiteSpace(dictionary["SubtitleLayout_Missing"] as string));
            Assert.IsFalse(string.IsNullOrWhiteSpace(dictionary["SubtitleLayout_Status"] as string));
            foreach (string key in new[] { "Config_CaptureBackend", "Config_CaptureDwm", "Config_CaptureLegacy", "Config_CaptureHelp",
                "Download_Slow", "Download_Quark", "Download_Install", "Link_OpenFailed",
                "Config_DialogueOptionsUnsupported", "Btn_Sync", "Help_Sync", "RepositoryDateUnavailable",
                "Repo_Checking", "Repo_NotChecked", "Repo_NotConfigured", "Repo_Newer", "Repo_LastKnown",
                "Repo_NotificationTitle", "Repo_NotificationMessage", "Pack_SelectDownload", "Pack_SelectOutput",
                "Pack_DownloadFailed", "Pack_InvalidSource", "Pack_InstallFailed",
                "Config_CpuDiagnostics", "Config_CpuDiagnostics_Tooltip",
                "Pack_InvalidOutput", "Pack_CopyUrl", "Pack_Copied", "Pack_CopyFailed", "Pack_Loaded", "Pack_Downloading" })
                Assert.IsFalse(string.IsNullOrWhiteSpace(dictionary[key] as string), culture + ": " + key);
            string title = string.Format((string)dictionary["Repo_NotificationTitle"], "原神");
            Assert.IsTrue(title.Contains("原神"));
            if (culture == "zh-CN") Assert.IsTrue(title.Contains("语言包仓库有更新"));
            foreach (string key in new[] { "Repo_NotificationMessage", "Repo_Newer", "Repo_LastKnown" })
                Assert.IsTrue(string.Format((string)dictionary[key], "2026-04-25 16:30:00").Contains("2026-04-25 16:30:00"));
        });

        [TestMethod]
        public void TrayBalloonClicksAreIsolatedAcrossQueuedUpdatesAndOverlapWarnings()
        {
            var posted = new Queue<Action>();
            var tray = new TrayNotifications(posted.Enqueue);
            var events = new List<string>();
            tray.Enqueue(() => events.Add("pack"), () => events.Add("open-pack"));
            tray.Enqueue(() => events.Add("overlap"), () => events.Add("open-overlap"));
            CollectionAssert.AreEqual(new[] { "pack" }, events);
            tray.Complete(clicked: false);
            tray.Complete(clicked: true);
            tray.Complete(clicked: true);
            posted.Dequeue()();
            CollectionAssert.AreEqual(new[] { "pack", "open-pack", "overlap" }, events);
            tray.Complete(clicked: false);
            posted.Dequeue()();
            Assert.AreEqual(3, events.Count);
            Assert.AreEqual(0, posted.Count);
        }

        [TestMethod]
        public void RemoveBeforeAdd_ReproducesMissingResourceDuringDynamicTextRefresh() => Sta(() =>
        {
            var host = new UserControl();
            ResourceDictionary old = UiLanguageResources.Load("zh-CN");
            old["PreviewRefreshTest"] = "preview text";
            host.Resources.MergedDictionaries.Add(old);
            var text = new TextBox(); host.Content = text;
            text.SetResourceReference(TextBox.TextProperty, "PreviewRefreshTest");
            bool missingObserved = false;
            text.TextChanged += (_, __) => missingObserved |= !host.Resources.Contains("SubtitleLayout_Missing");
            host.Resources.MergedDictionaries.Remove(old);
            Assert.IsTrue(missingObserved, "Removing the old dictionary must reproduce the transient resource gap.");
        });

        [TestMethod]
        public void LanguageSwap_KeepsResourcesAvailableThroughoutDynamicTextRefresh() => Sta(() =>
        {
            var host = new UserControl();
            var theme = new ResourceDictionary { ["theme-preserved"] = "theme" };
            host.Resources.MergedDictionaries.Add(theme);
            UiLanguageResources.Replace(host.Resources, "zh-CN");
            var text = new TextBox(); host.Content = text;
            text.SetResourceReference(TextBox.TextProperty, "SubtitleLayout_Sample");
            var callbacks = new List<string>();
            text.TextChanged += (_, __) => callbacks.Add((string)host.Resources["SubtitleLayout_Missing"]);
            foreach (string culture in new[] { "en-US", "ja-JP", "zh-CN", "en-US" })
            {
                UiLanguageResources.Replace(host.Resources, culture);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.AreEqual(UiLanguageResources.Load(culture)["SubtitleLayout_Sample"], text.Text);
                Assert.AreEqual(2, host.Resources.MergedDictionaries.Count);
                Assert.AreEqual("theme", host.FindResource("theme-preserved"));
            }
            Assert.IsTrue(callbacks.Count >= 4);
            Assert.IsTrue(callbacks.All(message => !string.IsNullOrEmpty(message)));
        });

        [TestMethod]
        public void LanguagePackBatch_CapturesBothOutputsBeforeAnotherGameIsSelected()
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try
            {
                var game = new GameConfig
                {
                    InputUrlTemplate = "https://example.org/a/source/{Language}",
                    OutputUrlTemplate = "https://example.org/a/output/{Language}",
                    MediumUrlTemplate = "https://example.org/a/medium/{Language}"
                };
                game.LanguageMapping.Add("JP", "JA");
                var selection = new[] { (true, "CHS", true), (true, "EN", false), (true, "JP", false) };
                var first = new SettingsWindow.LanguagePackBatch(root, "Genshin", game, selection);

                // The user changes both the game and the checked languages while input is in flight.
                selection[0] = (false, "CHS", true);
                selection[1] = (false, "EN", false);
                selection[2] = (true, "KR", false);
                var next = new SettingsWindow.LanguagePackBatch(root, "StarRail", new GameConfig
                {
                    TextMapFileListUrl = "https://example.org/b/list",
                    TextMapFileUrlTemplate = "https://example.org/b/{Path}"
                }, selection);

                Assert.AreEqual("Genshin", first.Game);
                Assert.AreEqual(3, first.Files.Count);
                Assert.AreEqual("https://example.org/a/source/CHS", first.Files[0].Url);
                Assert.AreEqual("https://example.org/a/output/EN", first.Files[1].Url);
                Assert.AreEqual("https://example.org/a/output/JA", first.Files[2].Url);
                Assert.AreEqual("https://example.org/a/medium/JA", first.Config.GetMediumDownloadUrl(first.Files[2].Language));
                Assert.AreEqual(Path.Combine(root, "Genshin", "TextMapJP.json"), first.Files[2].Path);
                Assert.AreEqual("https://example.org/b/list", next.Files.Single().Url);
                Assert.AreEqual(Path.Combine(root, "StarRail", "TextMapKR.json"), next.Files.Single().Path);
            }
            finally
            {
                foreach (string game in new[] { "Genshin", "StarRail" })
                {
                    string path = Path.Combine(root, game);
                    if (Directory.Exists(path)) Directory.Delete(path);
                }
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }

        [TestMethod]
        public void DialogueOptions_RequireAKnownForegroundIdentity()
        {
            foreach (string game in new[] { "Genshin", "StarRail", "Zenless", "BH3", "Wuthering",
                "Endfield", "SilverPalace", "AzurPromilia" })
                Assert.IsTrue(GameWindowLocator.SupportsCaptureIdentity(game), game);
            Assert.IsFalse(GameWindowLocator.SupportsCaptureIdentity("CustomGame"));
            Assert.IsFalse(GameWindowLocator.SupportsCaptureIdentity(null));
        }

        [TestMethod]
        public void LanguagePackSelection_OnlyReloadsAndPublishesTheAppliedSnapshot()
        {
            var applied = new SettingsWindow.MatchSelection("StarRail", "CHS", "EN", "JP");
            var pending = new SettingsWindow.MatchSelection("Genshin", "CHS", "EN", null);
            var later = new SettingsWindow.MatchSelection("StarRail", "CHS", "EN", "JP");
            Assert.IsTrue(applied.IsCurrent(applied, "StarRail"));
            Assert.IsFalse(pending.IsCurrent(applied, "StarRail"));
            Assert.IsFalse(pending.IsCurrent(pending, "StarRail"));
            Assert.IsFalse(applied.IsCurrent(later, "StarRail"), "A→B→A must discard the old A result.");
            WithPackBatch("Genshin", batch =>
            {
                Assert.IsFalse(applied.Uses(batch));
                Assert.IsTrue(pending.Uses(batch));
            }, "EN");
            WithPackBatch("StarRail", batch => Assert.IsFalse(applied.Uses(batch)), "KR");
            WithPackBatch("StarRail", batch => Assert.IsTrue(applied.Uses(batch)), "JP");
        }

        [TestMethod]
        public void LanguagePackBatch_MissingMediumDoesNotPublishAnySelectedLanguage()
        {
            WithPackBatch("Genshin", batch =>
            {
                string first = batch.Files[0].Path;
                File.WriteAllText(first, "installed");
                foreach (var file in batch.Files) File.WriteAllText(batch.StagingPath(file.Path), DownloadedMap);
                File.WriteAllText(batch.StagingPath(Path.Combine(batch.Folder, "TextMap_MediumCHS.json")), DownloadedMap);
                Assert.ThrowsExactly<InvalidDataException>(() => batch.Install());
                Assert.AreEqual("installed", File.ReadAllText(first));
                Assert.IsFalse(File.Exists(batch.Files[1].Path));
            }, "CHS", "EN");
        }

        [TestMethod]
        public void LanguagePackBatch_LateFailureRestoresMainMediumAndPreviouslyAbsentFiles()
        {
            WithPackBatch("Genshin", batch =>
            {
                var paths = new[] { "TextMapCHS.json", "TextMap_MediumCHS.json", "TextMapEN.json", "TextMap_MediumEN.json" }
                    .Select(name => Path.Combine(batch.Folder, name)).ToArray();
                foreach (string path in paths)
                {
                    if (path != paths[2]) File.WriteAllText(path, "old");
                    File.WriteAllText(batch.StagingPath(path), DownloadedMap);
                }
                using (File.Open(paths[3], FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.Throws<IOException>(() => batch.Install());
                Assert.AreEqual("old", File.ReadAllText(paths[0]));
                Assert.AreEqual("old", File.ReadAllText(paths[1]));
                Assert.IsFalse(File.Exists(paths[2]));
                Assert.AreEqual("old", File.ReadAllText(paths[3]));
            }, "CHS", "EN");
        }

        [TestMethod]
        public void LanguagePackBatch_PreservesStandaloneMapAcrossApplyAndUnrelatedPairRefresh()
        {
            WithPackBatch("StarRail", batch =>
            {
                var selection = new SettingsWindow.MatchSelection("StarRail", "EN", "JP", null,
                    Path.GetDirectoryName(batch.Folder));
                string map = Path.Combine(batch.Folder, "TextMapEN_TextMapJP.json");
                const string contents = "{\"Thank you\":\"ありがとう\"}";
                File.WriteAllText(map, contents);
                File.SetLastWriteTimeUtc(map, DateTime.UtcNow.AddHours(-1));
                Assert.IsTrue(selection.FilesExist());
                Assert.AreEqual("ありがとう", selection.Load(true).Content["Thank you"]);
                Assert.AreEqual(contents, File.ReadAllText(map));

                // Another pair now refreshes EN. JP is still missing, so retain the
                // standalone file but reject reuse of a now-stale translation.
                File.WriteAllText(batch.StagingPath(batch.Files.Single().Path), "{\"1\":\"Thank you\"}");
                batch.Install();
                Assert.AreEqual(contents, File.ReadAllText(map));
                var error = Assert.ThrowsExactly<InvalidDataException>(() => selection.Load(true));
                StringAssert.Contains(error.Message, "TextMapJP.json");
                Assert.AreEqual(contents, File.ReadAllText(map));
            }, "EN");
        }

        [TestMethod]
        public void LanguagePackBatch_SuccessUpdatesEachDestinationOnceAndOnlyInvalidatesRelatedCaches()
        {
            WithPackBatch("StarRail", batch =>
            {
                string file = batch.Files.Single().Path;
                File.WriteAllText(file, "old");
                File.WriteAllText(Path.Combine(batch.Folder, "TextMapCHS.json"), "chs");
                File.WriteAllText(Path.Combine(batch.Folder, "TextMapJP.json"), "jp");
                File.WriteAllText(batch.StagingPath(file), DownloadedMap);
                string[] caches = { "TextMapEN_TextMapJP.json", "TextMapEN_TextMapJP.dual.json", "TextMapCHS_TextMapJP_TextMapEN.json.matcher.bin",
                    "TextMapCHS_TextMapEN.json.search-reverse.matcher.bin" };
                string[] keep = { "TextMapCHS_TextMapJP.json", "TextMapEN_user.json", "TextMap_MediumEN.json" };
                foreach (string name in caches.Concat(keep)) File.WriteAllText(Path.Combine(batch.Folder, name), "cache");
                batch.Install();
                Assert.AreEqual(DownloadedMap, File.ReadAllText(file));
                foreach (string name in caches) Assert.IsFalse(File.Exists(Path.Combine(batch.Folder, name)), name);
                foreach (string name in keep) Assert.IsTrue(File.Exists(Path.Combine(batch.Folder, name)), name);
            }, "EN", "EN");
        }

        internal static void WithPackBatch(string game, Action<SettingsWindow.LanguagePackBatch> check, params string[] languages)
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(root, game);
            try
            {
                var config = new GameConfig
                {
                    InputUrlTemplate = "https://example.org/{Language}",
                    OutputUrlTemplate = "https://example.org/{Language}"
                };
                using (var batch = new SettingsWindow.LanguagePackBatch(root, game, config,
                    languages.Select((language, index) => (true, language, index == 0)).ToArray()))
                    check(batch);
                Assert.IsFalse(Directory.GetFiles(folder).Any(path => path.EndsWith(".tmp") || path.EndsWith(".bak")));
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    foreach (string path in Directory.GetFiles(folder)) File.Delete(path);
                    Directory.Delete(folder);
                }
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }

        [TestMethod]
        public void LanguagePackInstall_FailedReplacementPreservesInstalledFileAndAllowsRetry()
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string folder = SettingsWindow.EnsureLanguagePackFolder(root, "StarRail");
            string file = Path.Combine(folder, "TextMapEN.json");
            string staged = file + ".update.tmp";
            try
            {
                File.WriteAllText(staged, "installed");
                SettingsWindow.InstallLanguagePackFile(staged, file);
                Assert.Throws<IOException>(() => SettingsWindow.InstallLanguagePackFile(staged, file));
                Assert.AreEqual("installed", File.ReadAllText(file));
                File.WriteAllText(staged, "updated");
                SettingsWindow.InstallLanguagePackFile(staged, file);
                Assert.AreEqual("updated", File.ReadAllText(file));
                Assert.IsFalse(File.Exists(staged));
            }
            finally
            {
                File.Delete(staged);
                File.Delete(file);
                Directory.Delete(folder);
                Directory.Delete(root);
            }
        }

        [TestMethod]
        public void LanguagePackFolder_UsesSelectedGameAndRecreatesMissingDirectory()
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try
            {
                foreach (string game in new[] { "Genshin", "StarRail", "Genshin" })
                {
                    string expected = Path.Combine(root, game);
                    Assert.AreEqual(expected, SettingsWindow.EnsureLanguagePackFolder(root, game));
                    Assert.IsTrue(Directory.Exists(expected));
                    Assert.AreEqual(expected, SettingsWindow.EnsureLanguagePackFolder(root, game));
                    Directory.Delete(expected);
                }
                foreach (string invalid in new[] { "", ".", "..", @"..\other", @"C:\other" })
                    Assert.ThrowsExactly<ArgumentException>(() => SettingsWindow.EnsureLanguagePackFolder(root, invalid));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }

        private static void Sta(Action action)
        {
            Exception failure = null;
            var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start(); thread.Join();
            if (failure != null) throw new AssertFailedException(failure.ToString(), failure);
        }
    }
}
