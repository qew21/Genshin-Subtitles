using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Globalization;
using GI_Subtitles.Core.Config;
using GI_Subtitles.Core.Storage;
using GI_Subtitles.Models;
using GameStorageWindow = GI_Subtitles.Views.GameStorageWindow;
using GI_Subtitles.Common;
using static GI_Subtitles.Core.Config.Config;

namespace GI_Subtitles
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        private static Mutex _mutex = null;

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            base.OnSessionEnding(e);
            // Windows requires a synchronous answer. Another application can
            // still cancel logoff, so do not permanently request exit here.
            if (Core.UI.ExitCoordinator.Current.IsPublishing) e.Cancel = true;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            string appDir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
#if BORDERLESS_CAPTURE_PREVIEW
            if (Core.Screen.BorderlessCapturePreview.BootstrapIfUnpackaged(appDir))
            {
                Shutdown();
                return;
            }
#endif
            Directory.SetCurrentDirectory(appDir);
            const string appName = "GI-Subtitles";
            bool createdNew;

            _mutex = new Mutex(true, appName, out createdNew);

            // Never terminate a writer or a migration already in progress.
            // A deliberate restart can overlap the old process's shutdown.
            if (!createdNew)
            {
                bool acquired;
                try { acquired = _mutex.WaitOne(e.Args.Contains("Restart") ? 30000 : 0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                {
                    Shutdown();
                    return;
                }
            }

            // Load UI language resources before MainWindow is created
            LoadUILanguageResources();
            var previousMode = ShutdownMode;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (!PrepareGameData())
            {
                Shutdown();
                return;
            }
            ShutdownMode = previousMode;
            string configuredFont = Config.Get("Font", "Arial");
            string resolvedFont = ResolveSubtitleFontName(configuredFont);
            if (!string.Equals(configuredFont, resolvedFont, StringComparison.Ordinal))
            {
                Config.Set("Font", resolvedFont);
            }
            ApplySubtitleFont(resolvedFont);

            bool hasSubtitleColor = Config.Contains("SubtitleColor");
            string configuredSubtitleColor = "#FFFFFF";
            bool hasStringSubtitleColor = !hasSubtitleColor ||
                Config.TryGetString("SubtitleColor", out configuredSubtitleColor);
            if (!hasSubtitleColor)
            {
                // Backfill installations whose packaged defaults predate this setting.
                Config.Set("SubtitleColor", configuredSubtitleColor);
            }

            Color subtitleColor;
            if (!hasStringSubtitleColor ||
                !TryParseSubtitleColor(configuredSubtitleColor, out subtitleColor))
            {
                string messageTemplate = Current.TryFindResource("SubtitleColor_InvalidSaved") as string
                    ?? "The saved subtitle color '{0}' is invalid. It has been reset to white; choose a new color in Settings.";
                string title = Current.TryFindResource("SubtitleColor_InvalidSavedTitle") as string
                    ?? "Subtitle color reset";
                string invalidValue = hasStringSubtitleColor ? configuredSubtitleColor : "<non-string value>";
                Logger.Log.Error($"Invalid saved subtitle color '{invalidValue}'. Resetting it to #FFFFFF.");
                MessageBox.Show(
                    string.Format(CultureInfo.CurrentCulture, messageTemplate, invalidValue),
                    title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Config.Set("SubtitleColor", "#FFFFFF");
                subtitleColor = Colors.White;
            }
            ApplySubtitleColor(subtitleColor);

            base.OnStartup(e);
        }

        private bool PrepareGameData()
        {
            var storage = GameDataStorage.Current;
            string title = (string)FindResource("Storage_Title");
            string selected = Config.Get<string>("Game");
            try { StoragePaths.CheckNames(new[] { selected }); }
            catch (InvalidDataException ex)
            {
                Logger.Log.Error(ex);
                MessageBox.Show(string.Format((string)FindResource("Storage_InvalidGame"),
                    Path.Combine(storage.DefaultLocation, "Config.json"), selected),
                    title, MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            string reconnect = null;
            bool cancel = false;
            while (true)
            {
                try
                {
                    if (cancel) storage.CancelBeforeSwitch();
                    if (reconnect != null) storage.Reconnect(reconnect);
                    if (storage.HasPending) GameStorageWindow.RunMigration(storage);
                    if (!storage.IsDefault)
                    {
                        var games = GameCatalog.Load(storage.DefaultLocation);
                        if (storage.PrepareNewGames(GameCatalog.Directories(games, selected)))
                            GameStorageWindow.RunMigration(storage);
                    }
                    storage.EnsureGame(selected);
                    return true;
                }
                catch (Exception ex)
                {
                    cancel = false;
                    reconnect = null;
                    Logger.Log.Error(ex);
                    // A damaged or inaccessible journal must also be recoverable
                    // through retry, without falling back to the default drive.
                    bool canReconnect = false;
                    string cancelPath = null;
                    try
                    {
                        canReconnect = storage.CanReconnect;
                        if (storage.CanCancel) cancelPath = storage.PendingLocation;
                    }
                    catch (Exception readError) { Logger.Log.Error(readError); }

                    string key = canReconnect && cancelPath != null ? "Storage_ReconnectCopy" :
                        canReconnect ? "Storage_Reconnect" :
                        cancelPath != null ? "Storage_CancelMove" : "Storage_Retry";
                    bool offerAction = canReconnect || cancelPath != null;
                    string message = string.Format((string)FindResource(key), ex.Message, cancelPath);
                    var result = MessageBox.Show(message, title,
                        offerAction ? MessageBoxButton.YesNoCancel : MessageBoxButton.OKCancel,
                        MessageBoxImage.Warning, MessageBoxResult.Cancel);
                    if (result == MessageBoxResult.Cancel) return false;
                    if (result == MessageBoxResult.No)
                    {
                        if (!canReconnect) cancel = true;
                        else
                        {
                            if (cancelPath != null)
                            {
                                var action = MessageBox.Show(string.Format((string)FindResource("Storage_LocateOrUndo"), cancelPath),
                                    title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                                if (action == MessageBoxResult.Cancel) continue;
                                cancel = action == MessageBoxResult.No;
                            }
                            if (!cancel)
                                reconnect = GameStorageWindow.PickFolder(null, (string)FindResource("Storage_ReconnectFolder"));
                        }
                    }
                }
            }
        }

        public static void ApplySubtitleFont(string fontName)
        {
            Current.Resources["SubtitleFontFamily"] = new FontFamily(ResolveSubtitleFontName(fontName));
        }

        public static void ApplySubtitleColor(Color color)
        {
            var brush = new SolidColorBrush(color);
            if (brush.CanFreeze)
            {
                brush.Freeze();
            }
            Current.Resources["SubtitleForegroundBrush"] = brush;
        }

        internal static bool TryParseSubtitleColor(string value, out Color color)
        {
            color = Colors.White;
            if (string.IsNullOrWhiteSpace(value) || value.Length != 7 || value[0] != '#')
            {
                return false;
            }

            if (!byte.TryParse(value.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte red) ||
                !byte.TryParse(value.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte green) ||
                !byte.TryParse(value.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte blue))
            {
                return false;
            }

            color = Color.FromRgb(red, green, blue);
            return true;
        }

        public static string ResolveSubtitleFontName(string fontName)
        {
            FontFamily selectedFont = Fonts.SystemFontFamilies.FirstOrDefault(
                font => string.Equals(font.Source, fontName, StringComparison.OrdinalIgnoreCase));
            if (selectedFont != null)
            {
                return selectedFont.Source;
            }

            FontFamily arial = Fonts.SystemFontFamilies.FirstOrDefault(
                font => string.Equals(font.Source, "Arial", StringComparison.OrdinalIgnoreCase));
            return arial?.Source ?? SystemFonts.MessageFontFamily.Source;
        }

        /// <summary>
        /// Load UI language resources based on Config["UILang"] before any UI components are created
        /// </summary>
        private void LoadUILanguageResources()
        {
            try
            {
                string uiLang = Config.Get("UILang", "zh-CN");
                var culture = new CultureInfo(uiLang);
                CultureInfo.DefaultThreadCurrentCulture = culture;
                CultureInfo.DefaultThreadCurrentUICulture = culture;

                GI_Subtitles.Core.UI.UiLanguageResources.Replace(this.Resources, uiLang);
            }
            catch (Exception ex)
            {
                Logger.Log.Error("Failed to load UI language resources.", ex);
                throw new InvalidOperationException("UI language resources could not be loaded. Rebuild or reinstall the complete application; see the inner exception for the missing resource.", ex);
            }
        }
    }
}
