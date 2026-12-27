using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using GI_Subtitles.Core.Storage;
using GI_Subtitles.Models;
using GI_Subtitles.Services.Translation;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestTextSearchWindowCancellation
    {
        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr handle);

        [TestMethod]
        [Timeout(30000)]
        public void ReopeningModalSettingsKeepsExistingFavoritesAndSearchInteractive()
        {
            GetDispatcher().Invoke(() =>
            {
                string directory = Path.Combine(Path.GetTempPath(), "GI-Tools-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                var store = new GI_Subtitles.Core.Favorites.FavoriteStore(Path.Combine(directory, "test.db"));
                var games = new[] { new GameMetadata { Name = "ReviewGame" } };
                var owner = new Window();
                var dialog = new Window();
                var folder = new FavoritesWindow(store, games, "zh-CN");
                var search = new TextSearchWindow(games, directory, "zh-CN", "ReviewGame", "CHS", "EN", store);
                bool Enabled(Window w) => w.IsVisible && IsWindowEnabled(new WindowInteropHelper(w).Handle);
                try
                {
                    foreach (var w in new Window[] { owner, dialog, folder, search })
                    {
                        w.ShowActivated = false;
                        w.ShowInTaskbar = false;
                        w.WindowStartupLocation = WindowStartupLocation.Manual;
                        w.Left = w.Top = -10000;
                    }
                    owner.Show();
                    folder.Owner = search.Owner = owner;
                    folder.Query.Text = "retained";
                    search.Show();
                    folder.Show();
                    bool toolsEnabled = false, ownerDisabled = false;
                    dialog.Loaded += (sender, args) =>
                    {
                        try
                        {
                            toolsEnabled = Enabled(folder) && Enabled(search);
                            ownerDisabled = !Enabled(owner);
                        }
                        finally { dialog.Close(); }
                    };
                    SettingsWindow.ShowSettingsDialog(dialog);
                    Assert.IsTrue(toolsEnabled);
                    Assert.IsTrue(ownerDisabled);
                    Assert.IsTrue(Enabled(owner) && Enabled(folder) && Enabled(search));
                    Assert.AreEqual("retained", folder.Query.Text);
                }
                finally
                {
                    folder.Close();
                    search.Close();
                    owner.Close();
                    Directory.Delete(directory, true);
                }
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        [Timeout(30000)]
        public void ClearDuringLoad_DropsLateResultsErrorsAndHistory(bool removeLanguageMap)
        {
            RunScenario((window, directory, requests) =>
            {
                window.InputTextBox.Text = "冒险家协会";
                requests.Add(window.SearchAsync());
                Assert.IsFalse(window.SearchButton.IsEnabled);
                window.ClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(window.SearchButton.IsEnabled);
                Assert.IsTrue(window.InputTextBox.IsEnabled);
                Assert.IsEmpty(window.Results);
                if (removeLanguageMap)
                {
                    File.Delete(Path.Combine(directory, "ReviewGame", "TextMapEN.json"));
                }
                window.InputTextBox.Text = "清空后新输入的内容";
            }, (window, directory) =>
            {
                Assert.AreEqual("清空后新输入的内容", window.InputTextBox.Text);
                Assert.IsEmpty(window.Results);
                Assert.IsEmpty(window.SearchHistory);
                Assert.AreEqual(string.Empty, window.StatusText.Text);
                Assert.IsFalse(File.Exists(Path.Combine(directory, "TextSearchHistory.json")));
            });
        }

        [TestMethod]
        [Timeout(30000)]
        public void ClearThenSearchAgain_OnlyPublishesAndRecordsTheNewQuery()
        {
            RunScenario((window, directory, requests) =>
            {
                window.InputTextBox.Text = "冒险家协会";
                requests.Add(window.SearchAsync());
                window.ClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.InputTextBox.Text = "全年无休";
                requests.Add(window.SearchAsync());
                Assert.IsFalse(window.SearchButton.IsEnabled);
            }, (window, directory) =>
            {
                Assert.AreEqual("全年无休", window.InputTextBox.Text);
                Assert.HasCount(1, window.Results);
                Assert.AreEqual("全年无休", window.Results[0].Input);
                Assert.IsTrue(window.Results[0].IsMatch);
                Assert.HasCount(1, window.SearchHistory);
                Assert.AreEqual("全年无休", window.SearchHistory[0].Query);
                Assert.IsTrue(window.SearchButton.IsEnabled);
                Assert.IsTrue(window.InputTextBox.IsEnabled);
            });
        }

        [TestMethod]
        [Timeout(30000)]
        public void FavoriteSearchResultUpdatesOpenFolderAndSupportsFiltering()
        {
            GetDispatcher().Invoke(() =>
            {
                string directory = Path.Combine(Path.GetTempPath(), "GI-Favorites-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.Combine(directory, "SilverPalace"));
                var games = new[] { new GameMetadata { Name = "SilverPalace" } };
                var store = new GI_Subtitles.Core.Favorites.FavoriteStore(Path.Combine(directory, "test.db"));
                TextSearchWindow search = null;
                FavoritesWindow folder = null;
                try
                {
                    File.WriteAllText(Path.Combine(directory, "SilverPalace", "TextMapCHS.json"),
                        "{\"1667057002\":\"这次由你来重启好吗？\"}");
                    File.WriteAllText(Path.Combine(directory, "SilverPalace", "TextMapEN.json"),
                        "{\"1667057002\":\"Could you restart it this time?\"}");
                    search = new TextSearchWindow(games, directory, "zh-CN", "SilverPalace", "CHS", "EN", store);
                    folder = new FavoritesWindow(store, games, "zh-CN");
                    search.InputTextBox.Text = "这次由你来重启好吗？";
                    WaitForRequests(search.SearchAsync());
                    Assert.AreEqual(1, search.Results.Count);
                    var result = search.Results[0];
                    Assert.IsTrue(result.IsMatch);
                    var save = typeof(TextSearchWindow).GetMethod("SaveResult_Click", BindingFlags.Instance | BindingFlags.NonPublic);
                    for (int i = 0; i < 2; i++)
                        save.Invoke(search, new object[] { new Button { DataContext = result }, new RoutedEventArgs() });
                    Assert.AreEqual(1, folder.Cards.Items.Count);
                    folder.Query.Text = "other";
                    Assert.AreEqual(0, folder.Cards.Items.Count);
                    folder.Query.Text = "RESTART";
                    Assert.AreEqual(1, folder.Cards.Items.Count);
                    folder.Query.Clear();
                    store.Add(new GI_Subtitles.Core.Favorites.Dialogue("Genshin", "EN", "CHS", "Hello", "你好"));
                    Assert.AreEqual(2, folder.Cards.Items.Count);
                    folder.Games.SelectedItem = "Genshin";
                    Assert.AreEqual(1, folder.Cards.Items.Count);
                    folder.Languages.SelectedItem = "CHS → EN";
                    Assert.AreEqual(0, folder.Cards.Items.Count);
                    folder.Games.SelectedIndex = 0;
                    Assert.AreEqual(1, folder.Cards.Items.Count);
                    folder.ShowActivated = false;
                    folder.ShowInTaskbar = false;
                    folder.WindowStartupLocation = WindowStartupLocation.Manual;
                    folder.Left = folder.Top = -10000;
                    folder.Show();
                    folder.UpdateLayout();
                    var buttons = new List<Button>(FindButtons(folder.Cards.ItemContainerGenerator.ContainerFromIndex(0)));
                    Assert.AreEqual(2, buttons.Count);
                    string copied = null;
                    folder.CopyText = value => copied = value;
                    buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.AreEqual("这次由你来重启好吗？" + Environment.NewLine + "Could you restart it this time?", copied);
                    folder.ConfirmRemoval = () => false;
                    buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.AreEqual(2, store.Read().Count);
                    folder.ConfirmRemoval = () => true;
                    buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.AreEqual(1, store.Read().Count);
                    Assert.AreEqual("Genshin", store.Read()[0].Text.Game);

                }
                finally
                {
                    folder?.Close();
                    search?.Close();
                    Directory.Delete(directory, true);
                }
            });
        }

        private static IEnumerable<Button> FindButtons(DependencyObject parent)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is Button button) yield return button;
                foreach (var nested in FindButtons(child)) yield return nested;
            }
        }

        private static void RunScenario(
            Action<TextSearchWindow, string, List<Task>> whileLoading,
            Action<TextSearchWindow, string> afterLoading)
        {
            GetDispatcher().Invoke(() =>
            {
                string directory = Path.Combine(Path.GetTempPath(), "GI-Search-Cancel-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.Combine(directory, "ReviewGame"));
                TextSearchWindow window = null;
                try
                {
                    File.WriteAllText(Path.Combine(directory, "ReviewGame", "TextMapCHS.json"),
                        "{\"1\":\"冒险家协会全年无休。\"}");
                    File.WriteAllText(Path.Combine(directory, "ReviewGame", "TextMapEN.json"),
                        "{\"1\":\"The Adventurers Guild is open all year round.\"}");
                    window = new TextSearchWindow(new[] { new GameMetadata { Name = "ReviewGame" } },
                        directory, "zh-CN", "ReviewGame", "CHS", "EN");

                    // Hold the real loader's serialization gate to make Clear happen
                    // before completion without timing-dependent sleeps or user data.
                    object gate = typeof(TextSearchLookup).GetField("LoadLock",
                        BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                    var requests = new List<Task>();
                    Monitor.Enter(gate);
                    try
                    {
                        whileLoading(window, directory, requests);
                    }
                    finally
                    {
                        Monitor.Exit(gate);
                        WaitForRequests(Task.WhenAll(requests));
                    }
                    afterLoading(window, directory);
                }
                finally
                {
                    window?.Close();
                    Directory.Delete(directory, true);
                }
            });
        }

        private static void WaitForRequests(Task requests)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            var frame = new DispatcherFrame();
            timer.Tick += (sender, args) =>
            {
                if (requests.IsCompleted || DateTime.UtcNow >= deadline) frame.Continue = false;
            };
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            Assert.IsTrue(requests.IsCompleted, "Search requests did not finish after releasing the loader gate.");
            requests.GetAwaiter().GetResult();
        }

        [TestMethod]
        [DataRow("zh-CN")]
        [DataRow("en-US")]
        [DataRow("ja-JP")]
        public void StorageSummary_ShowsBreakdownAndAlwaysOffersMigration(string culture)
        {
            GetDispatcher().Invoke(() =>
            {
                var panel = new GameStorageSummary();
                var strings = GI_Subtitles.Core.UI.UiLanguageResources.Load(culture);
                panel.Resources.MergedDictionaries.Add(strings);
                var window = new Window
                {
                    Width = 680, Height = 310, Left = -10000, Top = -10000, Content = panel,
                    ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual
                };
                try
                {
                    window.Show();
                    int moves = 0, refreshes = 0;
                    panel.MoveRequested += (_, __) => moves++;
                    panel.RefreshRequested += (_, __) => refreshes++;
                    var sizes = new Dictionary<string, long> { ["a"] = 1024, ["b"] = 2048, ["delisted"] = 0 };
                    var names = new Dictionary<string, string> { ["a"] = "Alpha", ["b"] = "Beta" };
                    foreach (long free in new[] { 5L, 30L, 120L })
                    {
                        panel.ShowLoading("Beta");
                        panel.ShowUsage(new GameStorageUsage(sizes, free << 30, @"C:\Games", true), "b", names);
                        panel.Breakdown.IsExpanded = true;
                        window.UpdateLayout();
                        Assert.AreEqual("Beta", panel.SelectedName.Text);
                        Assert.AreEqual("2 KiB", panel.SelectedSize.Text);
                        Assert.AreEqual("3 KiB", panel.AllSize.Text);
                        Assert.AreEqual(free + " GiB", panel.CFree.Text);
                        Assert.AreEqual(3, panel.GameRows.Items.Count);
                        Assert.IsTrue(panel.MoveButton.IsVisible && panel.MoveButton.IsEnabled);
                        Assert.AreEqual(strings["Storage_Move"], panel.MoveButton.Content);
                        panel.MoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    Assert.AreEqual(3, moves);
                    panel.ShowError("Alpha", "Unavailable");
                    Assert.AreEqual(0, panel.GameRows.Items.Count);
                    Assert.AreEqual("—", panel.AllSize.Text);
                    Assert.IsTrue(panel.RefreshButton.IsEnabled);
                    panel.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.AreEqual(1, refreshes);
                    panel.ShowUsage(new GameStorageUsage(sizes, 80L << 30, @"E:\Games", false), "a", names);
                    Assert.AreEqual(strings["Storage_Choose"], panel.MoveButton.Content);
                    Assert.AreEqual("1 KiB", panel.SelectedSize.Text);
                }
                finally { window.Close(); }
            });
        }

        [TestMethod]
        [DataRow("zh-CN")]
        [DataRow("en-US")]
        [DataRow("ja-JP")]
        [Timeout(30000)]
        public void StorageMigration_RestorePreviewSchedulesOnlyAfterConfirmation(string culture)
        {
            GetDispatcher().Invoke(() =>
            {
                using (var paths = new TestGameDataStorage.TestFolders())
                {
                    var storage = paths.Open();
                    storage.Schedule(TestGameDataStorage.Games, paths.First);
                    storage.Resume(null);
                    var window = new GameStorageWindow(storage, TestGameDataStorage.Games)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000,
                        ShowInTaskbar = false, ShowActivated = false
                    };
                    var strings = GI_Subtitles.Core.UI.UiLanguageResources.Load(culture);
                    window.Resources.MergedDictionaries.Add(strings);
                    int stage = 0;
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
                    var deadline = DateTime.UtcNow.AddSeconds(8);
                    timer.Tick += (sender, args) =>
                    {
                        if (DateTime.UtcNow > deadline) { window.Close(); return; }
                        if (!window.SettingsPanel.IsEnabled || !window.IsVisible) return;
                        if (stage == 0 && window.Restore.IsVisible && window.CurrentPath.Text == paths.First)
                        {
                            stage++;
                            window.Restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        else if (stage == 1 && window.Confirm.IsVisible && window.TargetPath.Text == paths.Local &&
                            !storage.HasPending && Equals(window.Confirm.Content, strings["Storage_Confirm"]))
                        {
                            stage++;
                            window.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                    };
                    timer.Start();
                    try { Assert.IsTrue(window.ShowDialog() == true, "Stage " + stage + " - " + window.Status.Text); }
                    finally { timer.Stop(); }
                    Assert.AreEqual(2, stage);
                    Assert.IsTrue(storage.HasPending);
                    Assert.AreEqual(paths.First, storage.Location);
                    Assert.AreEqual(paths.Local, paths.RestartAndResume().Location);
                }
            });
        }

        [TestMethod]
        [Timeout(30000)]
        public void StorageMigration_BlocksCloseAndRestoresMainWindowOnFailureAndRetry()
        {
            GetDispatcher().Invoke(() =>
            {
                string root = Path.Combine(Path.GetTempPath(), "GI-Migration-UI-" + Guid.NewGuid().ToString("N"));
                string local = Path.Combine(root, "profile");
                string target = Path.Combine(root, "external");
                const string game = "ReviewGame";
                string alias = Path.Combine(local, game);
                string data = Path.Combine(alias, "TextMapCHS.json");
                var app = Application.Current;
                var main = app.MainWindow;
                var shutdown = app.ShutdownMode;
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var sentinel = new Window();
                try
                {
                    app.MainWindow = sentinel;
                    Directory.CreateDirectory(alias);
                    File.WriteAllText(data, "test data");
                    var storage = new GameDataStorage(local);
                    storage.Schedule(new[] { game }, target);
                    GameStorageWindow progress = null;
                    Action<GameStorageWindow> offscreen = window =>
                    {
                        progress = window;
                        window.WindowStartupLocation = WindowStartupLocation.Manual;
                        window.Left = window.Top = -10000;
                        window.ShowActivated = window.ShowInTaskbar = false;
                        app.MainWindow = window;
                    };

                    var interruption = new IOException("Interrupted after copying.");
                    bool closeBlocked = false;
                    storage.Checkpoint = phase =>
                    {
                        if (phase != "copied") return;
                        app.Dispatcher.Invoke(() =>
                        {
                            progress.Close();
                            closeBlocked = progress.IsVisible;
                        });
                        throw interruption;
                    };
                    var failure = Assert.Throws<IOException>(() => GameStorageWindow.RunMigration(storage, offscreen));
                    Assert.AreSame(interruption, failure);
                    Assert.IsTrue(closeBlocked);
                    Assert.IsFalse(progress.IsVisible);
                    Assert.AreSame(sentinel, app.MainWindow);
                    Assert.AreEqual("test data", File.ReadAllText(data));

                    app.MainWindow = null;
                    var restart = new GameDataStorage(local);
                    GameStorageWindow.RunMigration(restart, offscreen);
                    Assert.IsFalse(progress.IsVisible);
                    Assert.IsNull(app.MainWindow);
                    Assert.IsFalse(restart.HasPending);
                    Assert.AreEqual(Path.Combine(target, game), DirectoryJunction.ReadTarget(alias));
                    Assert.AreEqual("test data", File.ReadAllText(data));
                }
                finally
                {
                    app.MainWindow = main;
                    sentinel.Close();
                    app.ShutdownMode = shutdown;
                    if (DirectoryJunction.ReadTarget(alias) != null)
                        DirectoryJunction.Remove(alias, Path.Combine(target, game));
                    Directory.Delete(root, true);
                }
            });
        }

        private static readonly object StaGate = new object();
        private static Dispatcher _dispatcher;

        private static Dispatcher GetDispatcher()
        {
            lock (StaGate)
            {
                if (_dispatcher != null) return _dispatcher;
                if (Application.Current != null) return _dispatcher = Application.Current.Dispatcher;

                Exception failure = null;
                using (var ready = new ManualResetEventSlim())
                {
                    var thread = new Thread(() =>
                    {
                        try
                        {
                            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                            app.Resources.MergedDictionaries.Add(new ResourceDictionary
                            {
                                Source = new Uri("pack://application:,,,/GI-Subtitles;component/Resources/Strings.zh-CN.xaml")
                            });
                            _dispatcher = app.Dispatcher;
                        }
                        catch (Exception ex) { failure = ex; }
                        finally { ready.Set(); }
                        if (_dispatcher != null) Dispatcher.Run();
                    }) { IsBackground = true };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    ready.Wait();
                }
                if (failure != null) throw new AssertFailedException("Could not start the WPF test dispatcher.", failure);
                return _dispatcher;
            }
        }
    }
}
