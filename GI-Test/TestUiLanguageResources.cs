using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GI_Subtitles.Views;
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
                "Download_Slow", "Download_Quark", "Download_Install", "Link_OpenFailed" })
                Assert.IsFalse(string.IsNullOrWhiteSpace(dictionary[key] as string), culture + ": " + key);
        });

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
