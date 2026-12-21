using System;
using System.IO;
using System.Linq;
using GI_Subtitles.Core.Favorites;
using GI_Subtitles.Core.Input;
using GI_Subtitles.Models;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestFavorites
    {
        [TestMethod]
        public void UpgradeAddsFavoriteShortcutWithoutChangingCustomBindings()
        {
            var settings = new HotkeySettings();
            settings.Hotkeys.Add(new HotkeyData { Id = 9000, SelectedKey = 'Z' });
            HotkeySettingsManager.MergeMissingDefaults(settings);
            HotkeySettingsManager.MergeMissingDefaults(settings);
            Assert.AreEqual('Z', settings.Hotkeys.Single(x => x.Id == 9000).SelectedKey);
            var key = settings.Hotkeys.Single(x => x.Id == HotkeySettingsManager.FavoriteId);
            Assert.IsTrue(key.IsCtrl && key.IsAlt && !key.IsShift);
            Assert.AreEqual('S', key.SelectedKey);
        }

        [TestMethod]
        public void SaveDeduplicateRestartSearchAndRemove()
        {
            string dir = Path.Combine(Path.GetTempPath(), "收藏测试-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "Favorites.sqlite3");
            try
            {
                var start = DateTime.UtcNow;
                var store = new FavoriteStore(path);
                var text = new Dialogue("SilverPalace", "CHS", "EN + JP", "电胞🌟", "It's here.\nここにある");
                Assert.AreEqual("Favorites_None", FavoritesWindow.Save(null, store));
                Assert.IsFalse(File.Exists(path));
                int changes = 0;
                store.Changed += () => changes++;
                Assert.AreEqual("Favorites_Saved", FavoritesWindow.Save(text, store));
                Assert.AreEqual("Favorites_Exists", FavoritesWindow.Save(text, store));
                Assert.AreEqual(1, changes);
                Assert.IsTrue(store.Add(new Dialogue("Endfield", "CHS", "KR", text.Original, "안녕")));
                var other = new FavoriteStore(path);
                var items = other.Read();
                Assert.AreEqual(2, items.Count);
                Assert.AreEqual("안녕", items[0].Text.Translation);
                var saved = items[1];
                Assert.IsTrue(saved.SavedUtc >= start && saved.SavedUtc <= DateTime.UtcNow);
                Assert.AreEqual(DateTimeKind.Utc, saved.SavedUtc.Kind);
                Assert.AreEqual("电胞🌟" + Environment.NewLine + text.Translation, saved.Text.CopyText);
                foreach (string q in new[] { "🌟", " 电胞 ", "HERE", "ここ", "白银", "silver", "JP" })
                    Assert.IsTrue(saved.Matches(q, "白银之城"), q);
                Assert.IsFalse(saved.Matches("unrelated", "白银之城"));
                other.Remove(saved.Id);
                Assert.AreEqual("Endfield", store.Read().Single().Text.Game);
                Assert.IsTrue(store.Add(text));
                other.Remove(saved.Id);
                Assert.AreEqual(2, store.Read().Count);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        [TestMethod]
        public void InvalidDatabaseIsNotOverwritten()
        {
            string file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, "database damaged");
                Assert.ThrowsExactly<IOException>(() => new FavoriteStore(file).Read());
                Assert.AreEqual("database damaged", File.ReadAllText(file));
            }
            finally { File.Delete(file); }
        }
    }
}
