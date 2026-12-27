using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
