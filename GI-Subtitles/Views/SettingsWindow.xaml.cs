using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.Threading.Tasks;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.Window;
using System.Net.Http;
using System.Net.Http.Headers;
using Newtonsoft.Json;
using System.Windows.Forms;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.StartPanel;
using System.Text.RegularExpressions;
using System.Collections.ObjectModel;
using System.Reflection;
using Emgu.CV.CvEnum;
using PaddleOCRSharp;
using System.Drawing;
using System.Runtime.Remoting.Contexts;
using System.Threading;
using System.Windows.Markup;
using System.Collections;
using System.Globalization;
using System.Web.UI.WebControls;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using GI_Subtitles.Core.Config;
using GI_Subtitles.Core.Input;
using GI_Subtitles.Core.Overlay;
using GI_Subtitles.Core.Screen;
using GI_Subtitles.Core.Storage;
using GI_Subtitles.Core.UI;
using GI_Subtitles.Models;
using GI_Subtitles.Services.OCR;
using GI_Subtitles.Services.Translation;
using GI_Subtitles.Services.Video;
using GI_Subtitles.Common;
using static GI_Subtitles.Core.Config.Config;

namespace GI_Subtitles.Views
{
    /// <summary>
    /// SettingsWindow.xaml interaction logic
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private readonly Dictionary<(string Game, string Url, string Type), LanguagePackRepository> _repositories =
            new Dictionary<(string, string, string), LanguagePackRepository>();
        private LanguagePackRepository _repository;
        string Game = Config.Get<string>("Game");
        string InputLanguage = Config.Get<string>("Input");
        string OutputLanguage = Config.Get<string>("Output");
        string OutputLanguage2 = Config.Get<string>("Output2");
        private const int MaxRetries = 1; // Maximum number of retries
        private static readonly HttpClient client = new HttpClient();
        public Dictionary<string, string> contentDict = new Dictionary<string, string>();
        readonly Dictionary<string, string> OutputLanguages = new Dictionary<string, string>() { { "简体中文", "CHS" }, { "English", "EN" }, { "日本語", "JP" }, { "繁體中文", "CHT" }, { "Deutsch", "DE" }, { "Español", "ES" }, { "Français", "FR" }, { "Bahasa Indonesia", "ID" }, { "한국어", "KR" }, { "Português", "PT" }, { "Русский", "RU" }, { "ไทย", "TH" }, { "Tiếng Việt", "VI" } };
        readonly Dictionary<string, string> InputLanguages = new Dictionary<string, string>()
            {
                { "简体中文", "CHS"},
                { "繁體中文", "CHT"},
                { "English", "EN"},
                { "日本語", "JP"}
            };
        private List<GameMetadata> _supportedGames = new List<GameMetadata>();
        private GameConfig _currentGameConfig;
        private bool _isInitializingOutputSelection = true;
        private readonly SemaphoreSlim _dataLoadLock = new SemaphoreSlim(1, 1);
        private string _downloadBaselineGame;
        private string _downloadBaselineInputLanguage;
        private HashSet<string> _downloadBaselineOutputLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        readonly Stopwatch sw = new Stopwatch();
        readonly static string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GI-Subtitles");
        readonly string outpath = Path.Combine(dataDir, "out");
        private readonly OcrModels _models = new OcrModels(input => LoadEngine(input));
        internal OcrModels.Model ActiveOcr { get; private set; }
        internal bool EngineLoadFailed { get; private set; }
        public PaddleOCREngine engine => ActiveOcr?.Engine;
        private Bitmap bitmap;
        double Scale = 1;
        INotifyIcon notifyIcon;
        private readonly string _version;
        private readonly MainWindow _mainWindow;
        private readonly LiveOverlaySession _overlaySession;
        private readonly RegionPairSettings _pairSettings;
        private readonly ObservableCollection<RegionPairCard> _pairCards = new ObservableCollection<RegionPairCard>();
        private bool _legacyRegion2ReviewAutoSelected;
        private System.Windows.Controls.TabItem _requestedTab;
        private OcrIntervalSettingsView _ocrIntervalView;
        private bool _ocrIntervalBinding;
        private SubtitleIdleTimeoutSettingsView _subtitleIdleTimeoutView;
        private bool _subtitleIdleTimeoutBinding;
        private bool _syncingLayoutUi;
        private bool _subtitleStyleInitializing = true;
        private TextSearchWindow _textSearchWindow;

        public RegionPairSettings PairSettings
        {
            get { return _pairSettings; }
        }

        public event EventHandler OpenActivityLogRequested;
        public event EventHandler LogDenoiseChanged;

        // Windows API functions for registering and unregistering hotkeys
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        // Hotkey constants
        private const int HOTKEY_ID_1 = 9000;
        private const int HOTKEY_ID_2 = 9001;
        private const int HOTKEY_ID_3 = 9002;
        private const int HOTKEY_ID_4 = 9003;

        private const uint MOD_NONE = 0x0000;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CTRL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;

        private IntPtr _windowHandle;
        private ObservableCollection<HotkeyViewModel> _hotkeys;
        private bool REAL_CLOSE = false;
        public OptimizedMatcher Matcher;
        // Selector changes are drafts. Only Apply replaces this snapshot, including
        // when switching back to the same game while an earlier load is in flight.
        private MatchSelection _appliedMatch;
        // Matcher and ActiveOcr are published together for the applied selection.
        // Editing a dropdown or the draft's repair warning must not stop live OCR.
        public bool IsLiveMatchDataReady => engine != null && Matcher != null && contentDict.Count > 0 &&
            _appliedMatch.Game == _overlaySession.AppliedGame;
        private bool IsToolDataReady => IsLiveMatchDataReady && !IsDataIncomplete &&
            _appliedMatch.MatchesDraft(Game, InputLanguage,
                OutputSelector.SelectedItems.Cast<string>().Select(name => OutputLanguages[name]));

        public void SetAutoRecognitionStatus(string key)
        {
            AutoRecognitionStatus.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, key);
        }

        private bool _captureBackendInitialized;

        private void CaptureBackendSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_captureBackendInitialized || CaptureBackendSelector.SelectedIndex < 0) return;
            _mainWindow.SetLegacyScreenCapture(CaptureBackendSelector.SelectedIndex == 1);
        }

        private void AutoRecognizeGameCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            Config.Set("AutoRecognizeGame", AutoRecognizeGameCheckBox.IsChecked == true);
            _mainWindow?.AutoRecognitionSettingChanged();
        }

        // Used to suppress initial UILangSelector SelectionChanged events triggered by XAML default selection
        private bool _uiLangInitialized = false;

        public bool IsDataIncomplete
        {
            get { return (bool)GetValue(IsDataIncompleteProperty); }
            set { SetValue(IsDataIncompleteProperty, value); }
        }

        public static readonly DependencyProperty IsDataIncompleteProperty =
            DependencyProperty.Register("IsDataIncomplete", typeof(bool), typeof(SettingsWindow), new PropertyMetadata(false, OnIsDataIncompleteChanged));

        private static void OnIsDataIncompleteChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var window = d as SettingsWindow;
            if (window == null) return;

            bool isIncomplete = (bool)e.NewValue;
            if (window.IncompleteDataWarning != null)
            {
                window.IncompleteDataWarning.Visibility = isIncomplete ? Visibility.Visible : Visibility.Collapsed;
            }

            if (window.DownloadButton != null)
            {
                string key = isIncomplete ? "Data_Repair" : "Btn_Download_All";
                window.DownloadButton.Content = System.Windows.Application.Current.TryFindResource(key);
            }

            // Keep download URLs in sync with the current language selection
            window.RefreshUrl();
        }

        public SettingsWindow(
            string version,
            INotifyIcon notify,
            double scale,
            LiveOverlaySession overlaySession,
            MainWindow mainWindow)
        {
            if (overlaySession == null)
            {
                throw new ArgumentNullException(nameof(overlaySession));
            }
            if (mainWindow == null)
            {
                throw new ArgumentNullException(nameof(mainWindow));
            }

            _version = version;
            _mainWindow = mainWindow;
            _overlaySession = overlaySession;
            _appliedMatch = new MatchSelection(Game, InputLanguage, OutputLanguage, OutputLanguage2);
            _mainWindow.DebugSamplingOverlayEnabledChanged += MainWindow_DebugSamplingOverlayEnabledChanged;
            Closed += (sender, args) =>
                _mainWindow.DebugSamplingOverlayEnabledChanged -= MainWindow_DebugSamplingOverlayEnabledChanged;
            _pairSettings = new RegionPairSettings(overlaySession);
            _overlaySession.AdjustChanged += (sender, args) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    RefreshPairPage();
                    RefreshExtraPathDisplayRows();
                }));
            };
            InitializeComponent();
            SourceInitialized += (sender, args) => FitWindowToWorkingArea();
            Scale = scale;
            // Load UI language from config, default to zh-CN
            string uiLang = Config.Get("UILang", "zh-CN");
            ApplyLanguage(uiLang);

            // Sync UI language selector without triggering extra logic
            try
            {
                UILangSelector.SelectionChanged -= UILangSelector_SelectionChanged;
                var uiItem = UILangSelector.Items.Cast<ComboBoxItem>()
                    .FirstOrDefault(i => i.Tag is string tag && tag == uiLang);
                if (uiItem != null)
                {
                    // This may raise SelectionChanged again, but we will suppress it via _uiLangInitialized flag
                    UILangSelector.SelectedItem = uiItem;
                }
                UILangSelector.SelectionChanged += UILangSelector_SelectionChanged;
            }
            catch (Exception ex)
            {
                Logger.Log.Error($"Failed to sync UI language selector: {ex.Message}");
            }
            // From this point on, UILangSelector_SelectionChanged should start updating config
            _uiLangInitialized = true;

            // Initialize window title with current language and version
            UpdateWindowTitle();

            // Load games and current config
            LoadSupportedGames();
            LoadGameConfig(Game);

            GameSelector.SelectionChanged += OnGameSelectorChanged;

            // Initialize InputSelector items
            InputSelector.ItemsSource = GetAvailableInputLanguageNames(Game);
            InputSelector.SelectionChanged += OnInputSelectorChanged;

            // Initialize OutputSelector items
            OutputSelector.ItemsSource = GetAvailableOutputLanguageNames(Game);
            OutputSelector.SelectionChanged += OutputSelector_SelectionChanged;

            // Set initial selections
            GameSelector.SelectedValue = Game;

            var inputNames = InputLanguages.ToDictionary(x => x.Value, x => x.Key);
            if (inputNames.TryGetValue(InputLanguage, out var inputDisplayName) &&
                InputSelector.Items.Contains(inputDisplayName))
            {
                InputSelector.SelectedItem = inputDisplayName;
            }

            var outputNames = OutputLanguages.ToDictionary(x => x.Value, x => x.Key);
            if (outputNames.TryGetValue(OutputLanguage, out var primaryName) &&
                OutputSelector.Items.Contains(primaryName))
            {
                OutputSelector.SelectedItems.Add(primaryName);
            }
            if (!string.IsNullOrEmpty(OutputLanguage2) &&
                outputNames.TryGetValue(OutputLanguage2, out var secondName) &&
                OutputSelector.Items.Contains(secondName))
            {
                OutputSelector.SelectedItems.Add(secondName);
            }
            _isInitializingOutputSelection = false;
            OutputConfirmButton.IsEnabled = false;

            bool unavailable = !IsLanguageSelectableForGame(Game, InputLanguage) ||
                !IsLanguageSelectableForGame(Game, OutputLanguage) ||
                (!string.IsNullOrEmpty(OutputLanguage2) && !IsLanguageSelectableForGame(Game, OutputLanguage2));
            ReadDraftOutputs();
            CaptureDownloadSelectionBaseline();
            RefreshLanguagePackInfo();
            UpdateDefaultDownloadSelections();
            if (unavailable)
            {
                ShowUnavailableLanguage(Game);
            }
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.ServerCertificateValidationCallback += (sender, certificate, chain, sslPolicyErrors) => true;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/58.0.3029.110 Safari/537.3");
            if (contentDict.Count > 100)
            {
                Status.Content = string.Format((string)FindResource("Pack_Loaded"), contentDict.Count);
            }
            notifyIcon = notify;
            DataContext = this;

            // Initialize hotkey list
            InitializeHotkeys();
            Console.WriteLine("InitializeHotkeys");
            // Bind button events
            saveButton.Click += SaveButton_Click;
            resetButton.Click += ResetButton_Click;
            RegionPairCards.ItemsSource = _pairCards;
            RefreshPairPage();

            CaptureBackendSelector.SelectedIndex = _mainWindow.UseLegacyScreenCapture ? 1 : 0;
            _captureBackendInitialized = true;

            // Boolean flags
            AutoStartCheckBox.IsChecked = Config.Get("AutoStart", false);
            AutoRecognizeGameCheckBox.IsChecked = Config.Get("AutoRecognizeGame", false);
            PlayVoiceCheckBox.IsChecked = Config.Get("PlayVoice", true);
            SubtitleBackgroundCheckBox.IsChecked = Config.Get("SubtitleBackgroundEnabled", false);
            SubtitleOutlineCheckBox.IsChecked = Config.Get("SubtitleOutlineEnabled", true);
            _subtitleStyleInitializing = true;
            SubtitleFontComboBox.ItemsSource = System.Windows.Media.Fonts.SystemFontFamilies
                .OrderBy(font => font.Source, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            string configuredFont = App.ResolveSubtitleFontName(Config.Get("Font", "Arial"));
            SubtitleFontComboBox.SelectedItem = SubtitleFontComboBox.Items
                .Cast<System.Windows.Media.FontFamily>()
                .FirstOrDefault(font => string.Equals(font.Source, configuredFont, StringComparison.OrdinalIgnoreCase));
            InitializeSubtitleBackgroundChoices();
            SubtitleBackgroundOpacitySlider.Value = Math.Max(10, Math.Min(90, Config.Get("SubtitleBackgroundOpacity", 50)));
            SubtitleBackgroundOpacityValue.Text = $"{(int)SubtitleBackgroundOpacitySlider.Value}%";
            SubtitleSizeSlider.Value = Math.Max(12, Math.Min(48, Config.Get("Size", 20)));
            SubtitleSizeValue.Text = ((int)SubtitleSizeSlider.Value).ToString();
            SubtitleStylePreview.FontSize = Config.Get("Size", 20);
            SubtitleStylePreview.Effect = Config.Get("SubtitleOutlineEnabled", true)
                ? new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    Opacity = 0.85,
                    BlurRadius = 3,
                    ShadowDepth = 1
                }
                : null;
            UpdateSubtitleStylePreviewBackground();
            _subtitleStyleInitializing = false;
            RefreshSubtitlePreviewRegions();
            LogDenoiseCheckBox.IsChecked = Config.Get("LogDenoise", true);
            DebugSamplingOverlayCheckBox.IsChecked = _mainWindow.DebugSamplingOverlayEnabled;
            CpuDiagnosticsCheckBox.IsChecked = _mainWindow.CpuDiagnosticsEnabled;
            BindOcrIntervalSettings();
            BindSubtitleIdleTimeoutSettings();
            RefreshAppliedLayoutUi();
            IsVisibleChanged += SettingsWindow_IsVisibleChanged;
        }

        private void SettingsWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible)
            {
                BindOcrIntervalSettings();
                BindSubtitleIdleTimeoutSettings();
                RefreshAppliedLayoutUi();
                RefreshPairPage();
                if (_requestedTab != null)
                {
                    SettingsTabs.SelectedItem = _requestedTab;
                    _requestedTab = null;
                }
                else
                {
                    SelectRegionPairTabForLegacyReview();
                }
            }
        }

        public void OpenSettings()
        {
            Action open = () =>
            {
                if (IsVisible)
                {
                    if (WindowState == System.Windows.WindowState.Minimized)
                    {
                        WindowState = System.Windows.WindowState.Normal;
                    }

                    Activate();
                    return;
                }

                ShowSettingsDialog(this);
            };

            if (Dispatcher.CheckAccess())
            {
                open();
            }
            else
            {
                Dispatcher.Invoke(open);
            }
        }

        internal static void ShowSettingsDialog(Window dialog)
        {
            // ShowDialog disables every visible window on this dispatcher. The
            // modeless tools must stay usable across settings sessions.
            var tools = System.Windows.Application.Current.Windows.OfType<Window>()
                .Where(w => (w is FavoritesWindow || w is TextSearchWindow || w is ActivityLogWindow) && w.IsVisible)
                .ToArray();
            bool restored = false;
            void RestoreTools()
            {
                if (restored) return;
                restored = true;
                foreach (Window tool in tools)
                {
                    if (tool.IsVisible || !tool.IsLoaded) continue;
                    bool activate = tool.ShowActivated;
                    try
                    {
                        tool.ShowActivated = false;
                        tool.Show();
                    }
                    finally { tool.ShowActivated = activate; }
                }
            }

            void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
            {
                if (dialog.IsVisible) RestoreTools();
            }

            dialog.IsVisibleChanged += OnVisibilityChanged;
            try
            {
                foreach (Window tool in tools) tool.Hide();
                dialog.ShowDialog();
            }
            finally
            {
                dialog.IsVisibleChanged -= OnVisibilityChanged;
                RestoreTools();
            }
        }

        public void OpenOtherSettings() => OpenSettingsTab(OtherSettingsTab);

        private void OpenSettingsTab(System.Windows.Controls.TabItem tab)
        {
            Action open = () =>
            {
                if (!IsVisible)
                {
                    _requestedTab = tab;
                }

                SettingsTabs.SelectedItem = tab;
                if (tab == LanguagePackTab)
                {
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                        new Action(() => RepositoryBanner.BringIntoView()));
                }
                if (WindowState == System.Windows.WindowState.Minimized)
                {
                    WindowState = System.Windows.WindowState.Normal;
                }

                OpenSettings();
            };

            if (Dispatcher.CheckAccess())
            {
                open();
            }
            else
            {
                Dispatcher.Invoke(open);
            }
        }

        private void BindOcrIntervalSettings()
        {
            if (OcrIntervalTextBox == null)
            {
                return;
            }

            _ocrIntervalBinding = true;
            try
            {
                _ocrIntervalView = _overlaySession.OpenOcrIntervalSettings();
                OcrIntervalTextBox.Text = _ocrIntervalView.BoxText;
                UpdateOcrIntervalWarning();
            }
            finally
            {
                _ocrIntervalBinding = false;
            }
        }

        private void UpdateOcrIntervalWarning()
        {
            if (OcrIntervalOutOfRangeWarning == null || _ocrIntervalView == null
                || !_ocrIntervalView.IsOutOfRange)
            {
                if (OcrIntervalOutOfRangeWarning != null)
                {
                    OcrIntervalOutOfRangeWarning.Visibility = Visibility.Collapsed;
                    OcrIntervalOutOfRangeWarning.Text = string.Empty;
                }
                return;
            }

            string format = TryFindResource("Config_OcrInterval_OutOfRange") as string;
            OcrIntervalOutOfRangeWarning.Text = string.IsNullOrEmpty(format)
                ? string.Empty
                : string.Format(format, _ocrIntervalView.BoxText);
            OcrIntervalOutOfRangeWarning.Visibility = Visibility.Visible;
        }

        private void OcrIntervalTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_ocrIntervalBinding || _ocrIntervalView == null)
            {
                return;
            }

            _ocrIntervalView.BoxText = OcrIntervalTextBox.Text;
            _ocrIntervalView.Commit();
            OcrIntervalTextBox.Text = _ocrIntervalView.BoxText;
            UpdateOcrIntervalWarning();
        }

        private void BindSubtitleIdleTimeoutSettings()
        {
            if (SubtitleIdleTimeoutTextBox == null)
            {
                return;
            }

            _subtitleIdleTimeoutBinding = true;
            try
            {
                _subtitleIdleTimeoutView = _overlaySession.OpenSubtitleIdleTimeoutSettings();
                SubtitleIdleTimeoutTextBox.Text = _subtitleIdleTimeoutView.BoxText;
            }
            finally
            {
                _subtitleIdleTimeoutBinding = false;
            }
        }

        private void SubtitleIdleTimeoutTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_subtitleIdleTimeoutBinding || _subtitleIdleTimeoutView == null)
            {
                return;
            }

            _subtitleIdleTimeoutView.BoxText = SubtitleIdleTimeoutTextBox.Text;
            _subtitleIdleTimeoutView.Commit();
            SubtitleIdleTimeoutTextBox.Text = _subtitleIdleTimeoutView.BoxText;
        }

        private void FitWindowToWorkingArea()
        {
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget == null)
            {
                return;
            }

            var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
            var fromDevice = source.CompositionTarget.TransformFromDevice;
            var topLeft = fromDevice.Transform(new System.Windows.Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
            var bottomRight = fromDevice.Transform(new System.Windows.Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
            double availableWidth = Math.Max(320, bottomRight.X - topLeft.X - 24);
            double availableHeight = Math.Max(240, bottomRight.Y - topLeft.Y - 24);

            MinWidth = Math.Min(MinWidth, availableWidth);
            MinHeight = Math.Min(MinHeight, availableHeight);
            MaxWidth = availableWidth;
            MaxHeight = availableHeight;
            Width = Math.Min(Width, availableWidth);
            Height = Math.Min(Height, availableHeight);
        }

        public void RefreshPairPage()
        {
            RefreshSubtitlePreviewRegions();
            if (RegionPairCards == null)
            {
                return;
            }

            _pairCards.Clear();
            foreach (RegionPairCard card in _pairSettings.Cards)
            {
                _pairCards.Add(card);
            }

            if (RegionPairEmptyState != null)
            {
                RegionPairEmptyState.Visibility = _pairSettings.IsEmpty
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (AddRegionPairButton != null)
            {
                AddRegionPairButton.IsEnabled = _pairSettings.CanAdd;
            }

            if (RegionPairMigrationNotice != null)
            {
                RegionPairMigrationNotice.Visibility = _overlaySession.LegacyRegion2ReviewPending
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            UpdateVoicePrimaryHint();
        }

        private void SelectRegionPairTabForLegacyReview()
        {
            if (_legacyRegion2ReviewAutoSelected || !_overlaySession.LegacyRegion2ReviewPending)
            {
                return;
            }

            _legacyRegion2ReviewAutoSelected = true;
            if (SettingsTabs != null)
            {
                SettingsTabs.SelectedIndex = 2;
            }
        }

        private void UpdateVoicePrimaryHint()
        {
            if (VoicePrimaryHint == null)
            {
                return;
            }

            int ordinal = _pairSettings.VoicePrimaryOrdinal;
            if (ordinal <= 0)
            {
                VoicePrimaryHint.Text = TryFindResource("RegionPair_VoicePrimaryNone") as string ?? string.Empty;
                return;
            }

            string format = TryFindResource("RegionPair_VoicePrimaryCurrent") as string;
            VoicePrimaryHint.Text = string.IsNullOrEmpty(format)
                ? string.Empty
                : string.Format(format, ordinal);
        }

        private void AddRegionPair_Click(object sender, RoutedEventArgs e)
        {
            notifyIcon.AddRegionPair();
            RefreshPairPage();
        }

        private void PreviewAll_Click(object sender, RoutedEventArgs e)
        {
            _overlaySession.PreviewCaptureRegion(
                _overlaySession.HasValidCapture,
                RecognizeDarkScreenSubtitlesCheckBox.IsChecked == true);
            if (_overlaySession.LegacyRegion2ReviewPending)
            {
                _overlaySession.AcknowledgeLegacyRegion2Review();
                RefreshPairPage();
            }
        }

        private void AdjustRegion_Click(object sender, RoutedEventArgs e)
        {
            int pairId = PairIdFromSender(sender);
            if (pairId <= 0)
            {
                return;
            }

            _pairSettings.TryToggleRegionAdjust(pairId);
            RefreshPairPage();
        }

        private void SettingsWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Escape || _overlaySession.IsClickThrough)
            {
                return;
            }

            _pairSettings.CancelRegionAdjust();
            RefreshPairPage();
            RefreshExtraPathDisplayRows();
            e.Handled = true;
        }

        private void RegionPairCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var card = (sender as FrameworkElement)?.DataContext as RegionPairCard;
            if (card == null)
            {
                return;
            }

            _pairSettings.Select(card.Id);
            RefreshPairPage();
        }

        private void DeleteRegionPair_Click(object sender, RoutedEventArgs e)
        {
            int pairId = PairIdFromSender(sender);
            if (pairId <= 0)
            {
                return;
            }

            _pairSettings.Delete(pairId);
            RefreshPairPage();
        }

        private void BoxCapture_Click(object sender, RoutedEventArgs e)
        {
            int pairId = PairIdFromSender(sender);
            if (pairId <= 0)
            {
                return;
            }

            notifyIcon.BoxCapture(pairId);
            RefreshPairPage();
        }

        private void BoxDisplay_Click(object sender, RoutedEventArgs e)
        {
            int pairId = PairIdFromSender(sender);
            if (pairId <= 0)
            {
                return;
            }

            notifyIcon.BoxDisplay(pairId);
            RefreshPairPage();
        }

        private void DesignateVoicePrimary_Click(object sender, RoutedEventArgs e)
        {
            int pairId = PairIdFromSender(sender);
            if (pairId <= 0)
            {
                return;
            }

            _pairSettings.TryDesignate(pairId);
            RefreshPairPage();
        }

        private static int PairIdFromSender(object sender)
        {
            var element = sender as FrameworkElement;
            if (element == null)
            {
                return 0;
            }

            if (element.Tag is int id)
            {
                return id;
            }

            int parsed;
            return int.TryParse(element.Tag as string, out parsed) ? parsed : 0;
        }

        private void UILangSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Ignore initial SelectionChanged events fired during window construction
            if (!_uiLangInitialized)
            {
                return;
            }

            if (UILangSelector.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                // Delegate to unified language setter so that tray and config stay in sync
                SetUILanguage(tag);
            }
        }

        /// <summary>
        /// Set UI language from any caller (tray menu or settings window).
        /// Keeps Config, resources, tray text, hotkeys and selector in sync.
        /// </summary>
        /// <param name="cultureTag">Culture tag such as zh-CN / en-US / ja-JP.</param>
        public void SetUILanguage(string cultureTag)
        {
            try
            {
                // Temporarily suppress SelectionChanged side effects
                _uiLangInitialized = false;

                // Apply language resources and persist configuration
                ApplyLanguage(cultureTag);
                Config.Set("UILang", cultureTag);
                RefreshLanguagePackInfo();
                RefreshStorageUsage();
                if (SubtitleBackgroundColorComboBox != null)
                {
                    _subtitleStyleInitializing = true;
                    InitializeSubtitleBackgroundChoices();
                    _subtitleStyleInitializing = false;
                    UpdateSubtitleStylePreviewBackground();
                }

                // Sync combo box selection if it exists (even if hidden)
                if (UILangSelector != null)
                {
                    UILangSelector.SelectionChanged -= UILangSelector_SelectionChanged;
                    var uiItem = UILangSelector.Items.Cast<ComboBoxItem>()
                        .FirstOrDefault(i => i.Tag is string tag && tag == cultureTag);
                    if (uiItem != null)
                    {
                        UILangSelector.SelectedItem = uiItem;
                    }
                    UILangSelector.SelectionChanged += UILangSelector_SelectionChanged;
                }

                // Refresh tray menu texts
                if (notifyIcon != null)
                {
                    notifyIcon.RefreshMenuTexts();
                }

                // Re-initialize hotkeys to update descriptions with new language
                InitializeHotkeys();

                // Update window title so that it reflects the new language
                UpdateWindowTitle();
                UpdateOcrIntervalWarning();
                RefreshPairPage();
            }
            finally
            {
                // Re-enable SelectionChanged handling
                _uiLangInitialized = true;
            }
        }

        /// <summary>
        /// Update the Settings window title based on current language resources and version.
        /// </summary>
        private void UpdateWindowTitle()
        {
            try
            {
                string baseTitle = System.Windows.Application.Current?
                    .TryFindResource("App_Settings") as string;

                if (string.IsNullOrWhiteSpace(baseTitle))
                {
                    // Fallback to existing title if resource is missing
                    baseTitle = this.Title;
                }

                if (!string.IsNullOrEmpty(_version))
                {
                    this.Title = $"{baseTitle} ({_version})";
                }
                else
                {
                    this.Title = baseTitle;
                }
            }
            catch
            {
                // In case of any unexpected error, keep the current title
            }
        }

        private void ApplyLanguage(string cultureTag)
        {
            // Optional: set the thread culture (if you need it elsewhere)
            try
            {
                var culture = new CultureInfo(cultureTag);
                CultureInfo.DefaultThreadCurrentCulture = culture;
                CultureInfo.DefaultThreadCurrentUICulture = culture;
            }
            catch { /* Ignore invalid culture */ }

            bool wasInitializing = _subtitleStyleInitializing;
            _subtitleStyleInitializing = true;
            try
            {
                GI_Subtitles.Core.UI.UiLanguageResources.Replace(System.Windows.Application.Current.Resources, cultureTag);
            }
            finally { _subtitleStyleInitializing = wasInitializing; }
            if (!wasInitializing) RefreshSubtitlePreviewRegions();

            // Force refresh the bindings on the window
            this.InvalidateVisual();
        }

        public async Task Load()
        {
            // Startup calls Load from a worker. Keep snapshots and publication on the UI thread.
            await Dispatcher.InvokeAsync(() => CheckDataAsync()).Task.Unwrap();
        }

        private void LoadSupportedGames()
        {
            try
            {
                _supportedGames = GameCatalog.Load(dataDir);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                string error = $"Cannot load {Path.Combine(dataDir, "Games.json")}. Correct the file and restart GI-Subtitles. {ex.Message}";
                Logger.Log.Error(error);
                System.Windows.MessageBox.Show(error);
                GameSelector.IsEnabled = StorageSummary.IsEnabled = TextSearchButton.IsEnabled = false;
                StorageSummary.ShowError(Game, error);
                return;
            }

            // Current UI culture tag (zh-CN, en-US, ja-JP)
            string uiLang = Config.Get("UILang", "zh-CN");

            // Build a list of simple objects for the ComboBox to avoid binding errors
            // Each object has a Display property and the original Name (Internal ID)
            var displayList = _supportedGames.Select(g => new
            {
                Display = (g.DisplayNames != null && g.DisplayNames.TryGetValue(uiLang, out var localizedName))
                          ? localizedName : g.Name,
                Name = g.Name
            }).ToList();

            GameSelector.ItemsSource = displayList;
            GameSelector.SelectedValuePath = "Name";
        }

        private static bool IsLanguageSelectableForGame(string gameName, string language)
        {
            return GameConfigStore.SupportsLanguage(gameName, language);
        }

        private List<string> GetAvailableInputLanguageNames(string gameName)
        {
            return InputLanguages
                .Where(language => IsLanguageSelectableForGame(gameName, language.Value))
                .Select(language => language.Key)
                .ToList();
        }

        private List<string> GetAvailableOutputLanguageNames(string gameName)
        {
            return OutputLanguages
                .Where(language => IsLanguageSelectableForGame(gameName, language.Value))
                .Select(language => language.Key)
                .ToList();
        }

        private void RefreshLanguageOptionsForGame(string gameName, IEnumerable<string> selectedOutputNames)
        {
            string selectedInputName = InputSelector.SelectedItem as string;
            var selectedOutputs = selectedOutputNames?.ToList() ??
                                  OutputSelector.SelectedItems.Cast<string>().ToList();
            if (selectedOutputs.Count == 0)
            {
                var outputNames = OutputLanguages.ToDictionary(language => language.Value, language => language.Key);
                if (outputNames.TryGetValue(OutputLanguage, out string primaryName))
                {
                    selectedOutputs.Add(primaryName);
                }
                if (!string.IsNullOrEmpty(OutputLanguage2) &&
                    outputNames.TryGetValue(OutputLanguage2, out string secondName))
                {
                    selectedOutputs.Add(secondName);
                }
            }
            var inputOptions = GetAvailableInputLanguageNames(gameName);
            var outputOptions = GetAvailableOutputLanguageNames(gameName);

            InputSelector.ItemsSource = inputOptions;
            string configuredInputName = InputLanguages
                .FirstOrDefault(language => language.Value == InputLanguage).Key;
            string inputNameToRestore = selectedInputName ?? configuredInputName;
            InputSelector.SelectedItem = inputOptions.Contains(inputNameToRestore)
                ? inputNameToRestore
                : null;

            OutputSelector.ItemsSource = outputOptions;
            foreach (string outputName in selectedOutputs.Where(outputOptions.Contains))
            {
                OutputSelector.SelectedItems.Add(outputName);
            }
        }

        private void ShowUnavailableLanguage(string gameName)
        {
            if (gameName == "SilverPalace" || gameName == "AzurPromilia")
            {
                System.Windows.MessageBox.Show(string.Format(
                    (string)FindResource("SupportedPackLanguages"), gameName,
                    string.Join(" / ", GetAvailableOutputLanguageNames(gameName))));
                return;
            }
            string format = TryFindResource("TraditionalChineseUnavailable") as string ??
                            "Traditional Chinese text packs are unavailable for {0}. Select another input or output language.";
            System.Windows.MessageBox.Show(
                string.Format(CultureInfo.CurrentUICulture, format, gameName));
        }

        private void LoadGameConfig(string gameName)
        {
            string configPath = Path.Combine(dataDir, $"{gameName}.json");
            bool fileExists = File.Exists(configPath);
            _currentGameConfig = GameConfigStore.LoadOrCreate(
                configPath,
                () => CreateDefaultGameConfig(gameName),
                ex => Logger.Log.Error($"Failed to load {gameName}.json: {ex.Message}"));

            if (fileExists && gameName == "Genshin")
            {
                bool configChanged = false;
                string mediumUrl = "https://gitlab.com/Dimbreath/animegamedata2/-/raw/main/TextMap/TextMap_Medium{Language}.json?inline=false";

                _currentGameConfig.RepoUrl = MigrateGenshinRepositoryUrl(_currentGameConfig.RepoUrl, ref configChanged);
                _currentGameConfig.InputUrlTemplate = MigrateGenshinRepositoryUrl(_currentGameConfig.InputUrlTemplate, ref configChanged);
                _currentGameConfig.OutputUrlTemplate = MigrateGenshinRepositoryUrl(_currentGameConfig.OutputUrlTemplate, ref configChanged);
                _currentGameConfig.MediumUrlTemplate = MigrateGenshinRepositoryUrl(_currentGameConfig.MediumUrlTemplate, ref configChanged);

                if (string.IsNullOrEmpty(_currentGameConfig.MediumUrlTemplate))
                {
                    _currentGameConfig.MediumUrlTemplate = mediumUrl;
                    configChanged = true;
                }

                if (IsDimbreathGenshinConfig(_currentGameConfig))
                {
                    if (string.IsNullOrEmpty(_currentGameConfig.TextMapFileListUrl))
                    {
                        _currentGameConfig.TextMapFileListUrl = GameConfigStore.GenshinTextMapFileListUrl;
                        configChanged = true;
                    }
                    if (string.IsNullOrEmpty(_currentGameConfig.TextMapFileUrlTemplate))
                    {
                        _currentGameConfig.TextMapFileUrlTemplate = GameConfigStore.GenshinTextMapFileUrlTemplate;
                        configChanged = true;
                    }
                }

                if (configChanged)
                {
                    try
                    {
                        File.WriteAllText(configPath, JsonConvert.SerializeObject(_currentGameConfig, Formatting.Indented));
                        Logger.Log.Info($"Migrated cached repository URLs in {gameName}.json");
                    }
                    catch (Exception ex)
                    {
                        Logger.Log.Error($"Failed to update {gameName}.json during migration: {ex.Message}");
                    }
                }
            }

            if (fileExists && GameConfigStore.MigrateCachedRepository(
                configPath,
                gameName,
                _currentGameConfig,
                ex => Logger.Log.Error($"Failed to update {gameName}.json during migration: {ex.Message}")))
            {
                Logger.Log.Info($"Migrated cached repository URLs in {gameName}.json");
            }

            MigrateLanguageMappings(gameName, configPath);

            var key = (gameName, _currentGameConfig.RepoUrl, _currentGameConfig.RepoType);
            _repository = null;
            if (!string.IsNullOrWhiteSpace(key.RepoUrl) && !_repositories.TryGetValue(key, out _repository))
            {
                _repository = new LanguagePackRepository(key.RepoUrl, key.RepoType);
                _repositories.Add(key, _repository);
            }
        }

        private void MigrateLanguageMappings(string gameName, string configPath)
        {
            bool configChanged = false;
            if (_currentGameConfig.LanguageMapping == null)
            {
                _currentGameConfig.LanguageMapping = new Dictionary<string, string>();
            }

            bool isStarRailCatalog = IsStarRailCatalogConfig(_currentGameConfig);
            bool hasStarRailKoreanMapping = _currentGameConfig.LanguageMapping.TryGetValue(
                "KR", out string starRailKorean);
            if (gameName == "StarRail" &&
                (!hasStarRailKoreanMapping ||
                 (isStarRailCatalog && starRailKorean != "KR") ||
                 (!isStarRailCatalog && (starRailKorean == "KR" || starRailKorean == "MainKR"))))
            {
                // Catalog mode resolves all regular Korean parts by language code.
                // Direct custom URLs retain the legacy KR_0 entry point.
                _currentGameConfig.LanguageMapping["KR"] = isStarRailCatalog ? "KR" : "KR_0";
                configChanged = true;
            }
            else if (gameName == "Zenless" &&
                     GameConfigStore.MigrateZenlessLanguageMapping(_currentGameConfig))
            {
                // Zenless uses KO and an underscore-prefixed suffix in its
                // TextMap filenames, while the app uses KR/CHT internally.
                configChanged = true;
            }
            else if (gameName == "Endfield" &&
                     IsEndfieldRepositoryConfig(_currentGameConfig) &&
                     !_currentGameConfig.LanguageMapping.ContainsKey("CHT"))
            {
                // Existing Endfield configs predate the zh-TW mapping.
                _currentGameConfig.LanguageMapping["CHT"] = "zh-TW";
                configChanged = true;
            }

            if (gameName == "StarRail" && IsGenshinRepositoryConfig(_currentGameConfig))
            {
                // Older builds could carry the previously selected game's
                // object into a newly created StarRail.json. Repair that known
                // corrupted shape without overwriting legitimate custom repos.
                _currentGameConfig.RepoUrl = "https://gitlab.com/Dimbreath/turnbasedgamedata/-/refs/main/logs_tree/?format=json&offset=0&ref_type=HEADS";
                _currentGameConfig.RepoType = "GitLab";
                _currentGameConfig.InputUrlTemplate = GameConfigStore.StarRailLegacyTextMapUrlTemplate;
                _currentGameConfig.OutputUrlTemplate = GameConfigStore.StarRailLegacyTextMapUrlTemplate;
                _currentGameConfig.MediumUrlTemplate = null;
                _currentGameConfig.TextMapFileListUrl = GameConfigStore.StarRailTextMapFileListUrl;
                _currentGameConfig.TextMapFileUrlTemplate = GameConfigStore.StarRailTextMapFileUrlTemplate;
                _currentGameConfig.LanguageMapping["KR"] = "KR";
                configChanged = true;
            }

            if (!configChanged) return;

            try
            {
                File.WriteAllText(configPath, JsonConvert.SerializeObject(_currentGameConfig, Formatting.Indented));
                Logger.Log.Info($"Migrated language mappings in {gameName}.json");
            }
            catch (Exception ex)
            {
                Logger.Log.Error($"Failed to update Korean language mapping in {gameName}.json: {ex.Message}");
            }
        }

        private static bool IsGenshinRepositoryConfig(GameConfig config)
        {
            return (config.RepoUrl?.IndexOf("animegamedata", StringComparison.OrdinalIgnoreCase) >= 0) ||
                   (config.InputUrlTemplate?.IndexOf("animegamedata", StringComparison.OrdinalIgnoreCase) >= 0) ||
                   (config.OutputUrlTemplate?.IndexOf("animegamedata", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool IsStarRailCatalogConfig(GameConfig config)
        {
            return config != null &&
                   (string.Equals(config.TextMapFileListUrl, GameConfigStore.StarRailTextMapFileListUrl,
                        StringComparison.OrdinalIgnoreCase) ||
                    config.TextMapFileUrlTemplate?.IndexOf(
                        "/Dimbreath/turnbasedgamedata/", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool IsDimbreathGenshinConfig(GameConfig config)
        {
            const string repository = "gitlab.com/Dimbreath/animegamedata2/";
            return config != null &&
                   ((config.InputUrlTemplate?.IndexOf(repository, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (config.OutputUrlTemplate?.IndexOf(repository, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private static bool IsEndfieldRepositoryConfig(GameConfig config)
        {
            return config != null &&
                   (string.Equals(config.InputUrlTemplate, GameConfigStore.EndfieldTextMapUrlTemplate, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(config.OutputUrlTemplate, GameConfigStore.EndfieldTextMapUrlTemplate, StringComparison.OrdinalIgnoreCase));
        }

        private static string MigrateGenshinRepositoryUrl(string url, ref bool configChanged)
        {
            const string newRepository = "https://gitlab.com/Dimbreath/animegamedata2";
            const string repositoryPattern = @"^https://gitlab\.com/Dimbreath/AnimeGameData2*(?=/|$)";

            if (string.IsNullOrEmpty(url))
            {
                return url;
            }

            if (!Regex.IsMatch(url, repositoryPattern, RegexOptions.IgnoreCase))
            {
                return url;
            }

            // Match the complete repository path segment. This also repairs URLs
            // corrupted by the previous non-idempotent migration (animegamedata22...).
            string migratedUrl = Regex.Replace(
                url,
                repositoryPattern,
                newRepository,
                RegexOptions.IgnoreCase);
            migratedUrl = Regex.Replace(migratedUrl, "/-/raw/master/", "/-/raw/main/", RegexOptions.IgnoreCase);
            migratedUrl = Regex.Replace(migratedUrl, "/-/refs/master/", "/-/refs/main/", RegexOptions.IgnoreCase);

            configChanged |= !string.Equals(url, migratedUrl, StringComparison.Ordinal);
            return migratedUrl;
        }

        private GameConfig CreateDefaultGameConfig(string gameName)
        {
            var config = new GameConfig();
            switch (gameName)
            {
                case "Genshin":
                    config.RepoUrl = "https://gitlab.com/Dimbreath/animegamedata2/-/refs/main/logs_tree/TextMap?format=json&offset=0&ref_type=heads";
                    config.RepoType = "GitLab";
                    config.InputUrlTemplate = "https://gitlab.com/Dimbreath/animegamedata2/-/raw/main/TextMap/TextMap{Language}.json?inline=false";
                    config.OutputUrlTemplate = "https://gitlab.com/Dimbreath/animegamedata2/-/raw/main/TextMap/TextMap{Language}.json?inline=false";
                    config.MediumUrlTemplate = "https://gitlab.com/Dimbreath/animegamedata2/-/raw/main/TextMap/TextMap_Medium{Language}.json?inline=false";
                    config.TextMapFileListUrl = GameConfigStore.GenshinTextMapFileListUrl;
                    config.TextMapFileUrlTemplate = GameConfigStore.GenshinTextMapFileUrlTemplate;
                    break;
                case "StarRail":
                    config.RepoUrl = "https://gitlab.com/Dimbreath/turnbasedgamedata/-/refs/main/logs_tree/?format=json&offset=0&ref_type=HEADS";
                    config.RepoType = "GitLab";
                    config.InputUrlTemplate = GameConfigStore.StarRailLegacyTextMapUrlTemplate;
                    config.OutputUrlTemplate = GameConfigStore.StarRailLegacyTextMapUrlTemplate;
                    config.TextMapFileListUrl = GameConfigStore.StarRailTextMapFileListUrl;
                    config.TextMapFileUrlTemplate = GameConfigStore.StarRailTextMapFileUrlTemplate;
                    config.LanguageMapping["KR"] = "KR";
                    break;
                case "Zenless":
                    config.RepoUrl = "https://git.mero.moe/dimbreath/ZenlessData";
                    config.RepoType = "ZenlessGitMero";
                    config.InputUrlTemplate = GameConfigStore.ZenlessLegacyTextMapUrlTemplate;
                    config.OutputUrlTemplate = GameConfigStore.ZenlessLegacyTextMapUrlTemplate;
                    config.TextMapFileListUrl = GameConfigStore.ZenlessTextMapFileListUrl;
                    config.TextMapFileUrlTemplate = GameConfigStore.ZenlessTextMapFileUrlTemplate;
                    config.LanguageMapping = GameConfigStore.CreateZenlessLanguageMapping();
                    break;
                case "Wuthering":
                    config.RepoUrl = GameConfigStore.WutheringRepoUrl;
                    config.RepoType = "GitHubAtom";
                    config.InputUrlTemplate = GameConfigStore.WutheringTextMapUrlTemplate;
                    config.OutputUrlTemplate = GameConfigStore.WutheringTextMapUrlTemplate;
                    config.TestFile = "Wuthering.png";
                    config.LanguageMapping = new Dictionary<string, string>
                    {
                        ["CHS"] = "zh-Hans",
                        ["EN"] = "en",
                        ["JP"] = "ja",
                        ["KR"] = "ko",
                        ["FR"] = "fr",
                        ["DE"] = "de",
                        ["ES"] = "es",
                        ["PT"] = "pt",
                        ["RU"] = "ru",
                        ["TH"] = "th",
                        ["ID"] = "id",
                        ["VI"] = "vi"
                    };
                    break;
                case "Endfield":
                    config.RepoUrl = GameConfigStore.EndfieldRepoUrl;
                    config.RepoType = "GitHubAtom";
                    config.InputUrlTemplate = GameConfigStore.EndfieldTextMapUrlTemplate;
                    config.OutputUrlTemplate = GameConfigStore.EndfieldTextMapUrlTemplate;
                    config.LanguageMapping = GameConfigStore.CreateEndfieldLanguageMapping();
                    break;
                case "SilverPalace":
                case "AzurPromilia":
                    return StoryTextMapSource.CreateConfig(gameName);
                case "BH3":
                    config.Warning = "注意：崩坏三需要从群文件下载整理的数据，不像其他游戏一样有完全匹配的文本，暂时没有高质量仓库";
                    break;
            }
            return config;
        }

        public void RefreshUrl()
        {
            if (_currentGameConfig == null) return;

            bool useTextMapCatalog = HasCompleteTextMapCatalog(_currentGameConfig);
            string inputMappedLanguage = GetMappedLanguageLabel(InputLanguage);
            SetDownloadUrlTextBox(
                InputLangDownloadUrl,
                useTextMapCatalog ? null : _currentGameConfig.GetDownloadUrl(InputLanguage, true),
                useTextMapCatalog,
                inputMappedLanguage);
            if (string.IsNullOrEmpty(OutputLanguage))
                SetDownloadUrlTextBox(OutputLangDownloadUrl, string.Empty, false, string.Empty);
            else
                SetDownloadUrlTextBox(
                    OutputLangDownloadUrl,
                    useTextMapCatalog ? null : _currentGameConfig.GetDownloadUrl(OutputLanguage, false),
                    useTextMapCatalog,
                    GetMappedLanguageLabel(OutputLanguage));

            if (!string.IsNullOrEmpty(OutputLanguage2))
            {
                SetDownloadUrlTextBox(
                    OutputLangDownloadUrl2,
                    useTextMapCatalog ? null : _currentGameConfig.GetDownloadUrl(OutputLanguage2, false),
                    useTextMapCatalog,
                    GetMappedLanguageLabel(OutputLanguage2));
                SecondOutputDownloadPanel.Visibility = Visibility.Visible;
            }
            else
            {
                SetDownloadUrlTextBox(OutputLangDownloadUrl2, string.Empty, false, string.Empty);
                SecondOutputDownloadPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void SetDownloadUrlTextBox(
            System.Windows.Controls.TextBox textBox,
            string url,
            bool useTextMapCatalog,
            string mappedLanguage)
        {
            if (textBox == null) return;

            textBox.MouseLeftButtonUp -= UrlTextBox_MouseLeftButtonUp;
            if (useTextMapCatalog)
            {
                string labelFormat = TryFindResource("Download_AutoResolved") as string ??
                                     "Auto-resolved from catalog ({0})";
                string toolTip = TryFindResource("Download_AutoResolved_Tooltip") as string ??
                                 "The file URL is discovered from the repository when downloading.";
                textBox.Text = string.Format(CultureInfo.CurrentUICulture, labelFormat, mappedLanguage);
                textBox.ToolTip = toolTip;
                textBox.Cursor = System.Windows.Input.Cursors.Arrow;
                textBox.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
                textBox.TextDecorations = null;
                return;
            }

            textBox.Text = url ?? string.Empty;
            textBox.ToolTip = FindResource("Pack_CopyUrl");
            textBox.Cursor = System.Windows.Input.Cursors.Hand;
            textBox.Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush");
            textBox.TextDecorations = TextDecorations.Underline;
            textBox.MouseLeftButtonUp += UrlTextBox_MouseLeftButtonUp;
        }

        private static bool HasCompleteTextMapCatalog(GameConfig config)
        {
            return !string.IsNullOrWhiteSpace(config?.TextMapFileListUrl) &&
                   !string.IsNullOrWhiteSpace(config?.TextMapFileUrlTemplate);
        }

        private string GetMappedLanguageLabel(string language)
        {
            string mappedLanguage = _currentGameConfig.GetMappedLanguage(language);
            return string.IsNullOrWhiteSpace(mappedLanguage) ? language : mappedLanguage;
        }

        private void OnGameSelectorChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(sender is System.Windows.Controls.ComboBox comboBox))
            {
                return;
            }

            if (comboBox.SelectedValue is string newValue)
            {
                if (Game != newValue)
                {
                    if (!TryPrepareGame(newValue))
                    {
                        comboBox.SelectedValue = Game;
                        return;
                    }
                    var selectedOutputNames = OutputSelector.SelectedItems.Cast<string>().ToList();
                    bool unavailable = !IsLanguageSelectableForGame(newValue, InputLanguage) ||
                        selectedOutputNames.Any(name => !IsLanguageSelectableForGame(newValue, OutputLanguages[name]));
                    Game = newValue;
                    RefreshDialogueOptionAvailability();
                    LoadGameConfig(Game);
                    RefreshLanguageOptionsForGame(Game, selectedOutputNames);

                    if (unavailable)
                    {
                        ShowUnavailableLanguage(Game);
                    }

                    RefreshStorageUsage();

                    if (_currentGameConfig != null && !string.IsNullOrEmpty(_currentGameConfig.Warning))
                    {
                        System.Windows.MessageBox.Show(_currentGameConfig.Warning);
                    }

                    RefreshLanguagePackInfo();
                    UpdateDefaultDownloadSelections();
                    OutputConfirmButton.IsEnabled = true;
                }
            }
        }


        private void OnInputSelectorChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(sender is System.Windows.Controls.ComboBox comboBox))
            {
                return;
            }

            if (comboBox.SelectedItem is string selectedText)
            {
                string newValue = InputLanguages[selectedText];
                if (InputLanguage != newValue)
                {
                    InputLanguage = newValue;
                    RefreshLanguagePackInfo();
                    UpdateDefaultDownloadSelections();
                    OutputConfirmButton.IsEnabled = true;
                }
            }
        }

        private void OutputSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Enforce max 2 selected languages
            var listBox = sender as System.Windows.Controls.ListBox;
            if (listBox == null)
            {
                return;
            }

            if (listBox.SelectedItems.Count > 2)
            {
                // Deselect the last added item to keep max 2
                if (e.AddedItems != null && e.AddedItems.Count > 0)
                {
                    foreach (var added in e.AddedItems)
                    {
                        listBox.SelectedItems.Remove(added);
                        break;
                    }
                }
            }

            // Output selection is pending only. Loading and config updates are
            // intentionally deferred until the user clicks Apply.
            if (!_isInitializingOutputSelection && OutputConfirmButton != null)
            {
                ReadDraftOutputs();
                RefreshLanguagePackInfo();
                UpdateDefaultDownloadSelections();
                OutputConfirmButton.IsEnabled = true;
            }
        }

        private void ReadDraftOutputs()
        {
            var outputs = OutputSelector.SelectedItems.Cast<string>().Select(name => OutputLanguages[name]).ToArray();
            OutputLanguage = outputs.FirstOrDefault() ?? string.Empty;
            OutputLanguage2 = outputs.ElementAtOrDefault(1);
            DownloadOutputCheckBox.IsEnabled = outputs.Length != 0;
        }

        internal sealed class MatchSelection
        {
            private readonly string _folder;
            public string Game { get; }
            public string Input { get; }
            public string Output { get; }
            public string Second { get; }

            public MatchSelection(string game, string input, string output, string second, string root = null)
            {
                Game = game;
                _folder = Path.Combine(root ?? dataDir, game);
                Input = input;
                Output = output;
                Second = second;
            }

            public bool IsCurrent(MatchSelection applied, string appliedGame) =>
                this == applied && Game == appliedGame;

            public bool MatchesDraft(string game, string input, IEnumerable<string> outputs) =>
                Game == game && Input == input && outputs.SequenceEqual(
                    string.IsNullOrEmpty(Second) ? new[] { Output } : new[] { Output, Second });

            public bool Uses(LanguagePackBatch batch) =>
                batch.Game == Game && batch.Files.Any(file =>
                    file.Language == Input || file.Language == Output || file.Language == Second);

            private string PathFor(string language) => Path.Combine(_folder, $"TextMap{language}.json");
            private string[] Sources => new[] { Input, Output, Second }
                .Where(lang => !string.IsNullOrEmpty(lang)).Select(PathFor).Distinct().ToArray();

            // Merged legacy maps can be usable without the original source files.
            // An absent timestamp is unknown and must never trigger an update.
            internal DateTimeOffset? OldestSourceTime()
            {
                if (string.IsNullOrEmpty(Input) || string.IsNullOrEmpty(Output)) return null;
                var files = Sources.Select(path => new FileInfo(path)).ToArray();
                if (files.Any(file => !file.Exists)) return null;
                return files.Min(file => file.LastWriteTimeUtc);
            }
            private string LegacyOutputPath => string.IsNullOrEmpty(Second) ? PathFor(Output) :
                Path.Combine(_folder, $"TextMap{Output}_TextMap{Second}.json");
            private string OutputPath => string.IsNullOrEmpty(Second) ? PathFor(Output) :
                VoiceContentHelper.MultiOutputPath(PathFor(Output), PathFor(Second));
            private string ContentPath => Path.Combine(_folder, $"TextMap{Input}_{Path.GetFileName(LegacyOutputPath)}");

            public bool MissingMedium => Game == "Genshin" && Sources.Any(path => File.Exists(path) &&
                !File.Exists(VoiceContentHelper.GetGenshinMediumFilePath(path)));

            public bool FilesExist() => !MissingMedium && (Sources.All(File.Exists) || File.Exists(ContentPath)
                || (File.Exists(PathFor(Input)) && (File.Exists(OutputPath) || File.Exists(LegacyOutputPath))));

            public LoadedMatchData Load(bool renew)
            {
                using var guard = GameDataStorage.ForRoot(Path.GetDirectoryName(_folder)).HoldForDownload(Game);
                string input = PathFor(Input);
                string output = OutputPath;
                string[] sources = Sources;
                if (sources.All(File.Exists))
                {
                    if (!string.IsNullOrEmpty(Second))
                        VoiceContentHelper.BuildMultiOutputJson(input, PathFor(Output), PathFor(Second));
                }
                else
                {
                    // Older hand-installed packs can supply the merged map alone. Never
                    // delete their only copy on Apply, or mix it with newer partial updates.
                    if (!string.IsNullOrEmpty(Second) && File.Exists(input) && !File.Exists(output) &&
                        !File.Exists(ContentPath) && File.Exists(LegacyOutputPath))
                    {
                        // Older dual-output packs shared a filename with text search.
                        // Require an actual ID match with stacked translations.
                        var ids = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(input));
                        var legacy = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(LegacyOutputPath));
                        if (!legacy.Any(p => ids.ContainsKey(p.Key) && p.Value?.Contains("\n") == true))
                            throw new InvalidDataException($"Not a dual-output map: {LegacyOutputPath}. Install " +
                                string.Join(", ", sources.Where(path => !File.Exists(path))));
                        output = LegacyOutputPath;
                    }
                    bool combinedOutput = !string.IsNullOrEmpty(Second) && File.Exists(input) && File.Exists(output);
                    string standalone = combinedOutput ? output : ContentPath;
                    var dependencies = combinedOutput ? new[] { PathFor(Output), PathFor(Second) } : sources;
                    if (!File.Exists(standalone) || dependencies.Any(path => File.Exists(path) &&
                        File.GetLastWriteTimeUtc(path) > File.GetLastWriteTimeUtc(standalone)))
                        throw new InvalidDataException($"Cannot rebuild {standalone}. Install missing files: " +
                            string.Join(", ", sources.Where(path => !File.Exists(path))));
                    Logger.Log.Info($"Using standalone merged language pack: {standalone}");
                    renew = false;
                }
                return MatchDataLoader.Load(input, output, ContentPath, Input,
                    Output == "CHS" ? "旅行者" : "Traveler", renew);
            }
        }

        public bool FileExists() => _appliedMatch.FilesExist();
        public bool HasMissingRequiredMediumData() => _appliedMatch.MissingMedium;

        private void InvalidateMatchData()
        {
            Matcher = null;
            contentDict = new Dictionary<string, string>();
            _mainWindow.InvalidateSubtitleMatches();
        }

        private async Task CheckDataAsync(bool renew = false)
        {
            var selection = _appliedMatch;
            string game = selection.Game;
            string inputLanguage = selection.Input;
            string outputLanguage = selection.Output;
            string outputLanguage2 = selection.Second;
            string packLabel = string.IsNullOrEmpty(outputLanguage2)
                ? $"{inputLanguage} -> {outputLanguage}"
                : $"{inputLanguage} -> {outputLanguage}+{outputLanguage2}";

            Stopwatch loadStopwatch = Stopwatch.StartNew();
            await _dataLoadLock.WaitAsync();
            bool loadingModel = false;
            try
            {
                if (!selection.IsCurrent(_appliedMatch, _overlaySession.AppliedGame)) return;
                EngineLoadFailed = false;
                Status.Content = FindResource("Status_Loading");
                _overlaySession.NoteLanguagePackLoadStarted(packLabel);
                GameDataStorage.Current.ValidateGame(game);
                if (!selection.FilesExist())
                {
                    Status.Content = FindResource("AutoRecognition_Data");
                    _overlaySession.NoteLanguagePackLoadFinished(packLabel, false);
                    OutputConfirmButton.IsEnabled = true;
                    return;
                }

                var (model, loaded, modelMs, lockWaitMs) = await Task.Run(() =>
                {
                    loadingModel = true;
                    var stage = Stopwatch.StartNew();
                    var ocr = _models.Get(selection.Input);
                    loadingModel = false;
                    long modelTime = stage.ElapsedMilliseconds;
                    stage.Restart();
                    lock (TextSearchLookup.LoadLock)
                    {
                        long wait = stage.ElapsedMilliseconds;
                        return (ocr, selection.Load(renew), modelTime, wait);
                    }
                });

                if (!selection.IsCurrent(_appliedMatch, _overlaySession.AppliedGame)) return;
                if (loaded.Content.Count == 0)
                    throw new InvalidDataException($"No matching entries in {game} ({packLabel}).");

                ActiveOcr = model;
                contentDict = loaded.Content;
                Matcher = loaded.Matcher;
                _overlaySession.SetDialogueLanguages(inputLanguage, outputLanguage, outputLanguage2);
                if (Config.Get<bool>("Debug", false))
                {
                    Logger.Log.Info(
                        $"[Matcher readiness] assigned game={game}, entries={contentDict.Count}, " +
                        $"fromCache={loaded.LoadedFromMatcherCache}, elapsedMs={loadStopwatch.Elapsed.TotalMilliseconds:F1}, " +
                        $"ocrModelMs={modelMs}, lookupLockWaitMs={lockWaitMs}");
                }
                Status.Content = string.Format((string)FindResource("Pack_Loaded"), contentDict.Count) + "  " + packLabel;
                Logger.Log.Debug(Status.Content);
                _overlaySession.NoteLanguagePackLoadFinished(packLabel, true);
            }
            catch (Exception ex)
            {
                Logger.Log.Error(ex);
                if (selection.IsCurrent(_appliedMatch, _overlaySession.AppliedGame))
                {
                    EngineLoadFailed = loadingModel;
                    InvalidateMatchData();
                    Status.Content = ex.Message;
                    _overlaySession.NoteLanguagePackLoadFinished(packLabel, false);
                    OutputConfirmButton.IsEnabled = true;
                }
            }
            finally
            {
                _dataLoadLock.Release();
                RefreshLanguagePackInfo();
                RefreshStorageUsage();
            }
        }

        private string RefreshLanguagePackInfo()
        {
            RefreshUrl();
            try
            {
                string folder = GameDataStorage.Current.ResolveGameDirectory(Game);
                string FileInfoText(string language)
                {
                    string path = Path.Combine(folder, $"TextMap{language}.json");
                    return File.Exists(path)
                        ? string.Format((string)FindResource("Pack_Modified"), path, File.GetLastWriteTime(path))
                        : string.Format((string)FindResource("Pack_NotFound"), path);
                }

                // Show the draft's folder and files together, even while another game is downloading.
                LanguagePackFolderPath.Text = folder;
                inputFilePathDate.Text = FileInfoText(InputLanguage);
                outputFilePathDate.Text = string.IsNullOrEmpty(OutputLanguage)
                    ? (string)FindResource("Pack_NoOutput") : FileInfoText(OutputLanguage);
                SecondOutputInfo.Visibility = SecondOutputDownloadPanel.Visibility;
                outputFilePathDate2.Text = string.IsNullOrEmpty(OutputLanguage2) ? "" : FileInfoText(OutputLanguage2);
                IsDataIncomplete = new MatchSelection(Game, InputLanguage, OutputLanguage, OutputLanguage2).MissingMedium;
                return folder;
            }
            catch (Exception ex)
            {
                Logger.Log.Error(ex);
                LanguagePackFolderPath.Text = string.Format((string)FindResource("Link_OpenFailed"), Game);
                inputFilePathDate.Text = string.Format((string)FindResource("Storage_Error"), ex.Message);
                outputFilePathDate.Text = outputFilePathDate2.Text = "";
                IsDataIncomplete = false;
                return null;
            }
            finally
            {
                RefreshRepositoryStatus();
            }
        }

        private void UpdateDefaultDownloadSelections()
        {
            if (DownloadInputCheckBox == null || DownloadOutputCheckBox == null || DownloadOutput2CheckBox == null)
            {
                return;
            }

            var currentOutputs = GetOutputLanguageSet();
            bool selectionChanged =
                !string.Equals(InputLanguage, _downloadBaselineInputLanguage, StringComparison.OrdinalIgnoreCase) ||
                !currentOutputs.SetEquals(_downloadBaselineOutputLanguages) ||
                !string.Equals(Game, _downloadBaselineGame, StringComparison.OrdinalIgnoreCase);

            if (!selectionChanged)
            {
                // Keep the existing update behavior: when languages are unchanged,
                // all selected packs stay checked by default.
                DownloadInputCheckBox.IsChecked = true;
                DownloadOutputCheckBox.IsChecked = !string.IsNullOrEmpty(OutputLanguage);
                DownloadOutput2CheckBox.IsChecked = !string.IsNullOrEmpty(OutputLanguage2);
                return;
            }

            DownloadInputCheckBox.IsChecked = IsLanguagePackMissing(InputLanguage);
            DownloadOutputCheckBox.IsChecked = IsLanguagePackMissing(OutputLanguage);
            DownloadOutput2CheckBox.IsChecked =
                !string.IsNullOrEmpty(OutputLanguage2) && IsLanguagePackMissing(OutputLanguage2);
        }

        private void UpdateDownloadSelectionsForMissingPacks()
        {
            DownloadInputCheckBox.IsChecked = IsLanguagePackMissing(InputLanguage);
            DownloadOutputCheckBox.IsChecked = IsLanguagePackMissing(OutputLanguage);
            DownloadOutput2CheckBox.IsChecked =
                !string.IsNullOrEmpty(OutputLanguage2) && IsLanguagePackMissing(OutputLanguage2);
        }

        private void CaptureDownloadSelectionBaseline()
        {
            _downloadBaselineGame = Game;
            _downloadBaselineInputLanguage = InputLanguage;
            _downloadBaselineOutputLanguages = GetOutputLanguageSet();
        }

        private HashSet<string> GetOutputLanguageSet()
        {
            var languages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(OutputLanguage))
            {
                languages.Add(OutputLanguage);
            }
            if (!string.IsNullOrWhiteSpace(OutputLanguage2))
            {
                languages.Add(OutputLanguage2);
            }
            return languages;
        }

        private bool IsLanguagePackMissing(string language)
        {
            if (string.IsNullOrWhiteSpace(language))
            {
                return false;
            }

            string filePath = Path.Combine(dataDir, Game, $"TextMap{language}.json");
            if (!File.Exists(filePath))
            {
                return true;
            }

            if (Game == "Genshin")
            {
                string mediumFilePath = VoiceContentHelper.GetGenshinMediumFilePath(filePath);
                return string.IsNullOrEmpty(mediumFilePath) || !File.Exists(mediumFilePath);
            }

            return false;
        }

        private bool RefreshRepositoryStatus()
        {
            string Localized(string key) => (string)FindResource(key);
            SyncButton.IsEnabled = _repository != null && !_repository.Checking;
            bool newer = false;
            string time = _repository?.Modified?.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (_repository == null)
                RepoModifiedDate.Text = Localized("Repo_NotConfigured");
            else if (_repository.Checking)
                RepoModifiedDate.Text = Localized("Repo_Checking");
            else if (_repository.Failed)
                RepoModifiedDate.Text = time == null ? Localized("RepositoryDateUnavailable")
                    : string.Format(Localized("Repo_LastKnown"), time);
            else if (time == null)
                RepoModifiedDate.Text = Localized("Repo_NotChecked");
            else
            {
                var selection = new MatchSelection(Game, InputLanguage, OutputLanguage, OutputLanguage2);
                newer = _repository.IsNewerThan(selection.OldestSourceTime());
                RepoModifiedDate.Text = newer ? string.Format(Localized("Repo_Newer"), time) : time;
            }

            RepositoryBanner.SetResourceReference(Border.BackgroundProperty, newer ? "AccentSoftBrush" : "SurfaceBrush");
            RepoModifiedDate.SetResourceReference(TextElement.ForegroundProperty,
                newer ? "AccentHoverBrush" : "TextPrimaryBrush");
            PackUpdateDot.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
            return newer;
        }

        internal async Task CheckRepositoryDateAsync(bool notify = false)
        {
            var source = _repository;
            if (source == null || source.Checking) return;
            var applied = _appliedMatch;
            var draft = (Game, InputLanguage, OutputLanguage, OutputLanguage2);
            try
            {
                var check = source.CheckAsync(client.GetStringAsync);
                RefreshRepositoryStatus();
                await check;
            }
            catch (Exception ex)
            {
                Logger.Log.Error($"Language pack repository check failed for {draft.Game}: {ex.Message}");
            }

            if (source != _repository || Dispatcher.HasShutdownStarted) return;
            bool newer = RefreshRepositoryStatus();
            // A late startup result may update the date, but must not advertise
            // another game or a different selection while editing or downloading.
            if (!notify || !newer || IsVisible || !DownloadButton.IsEnabled || applied != _appliedMatch ||
                draft != (Game, InputLanguage, OutputLanguage, OutputLanguage2) || Game != applied.Game)
                return;

            var metadata = _supportedGames.FirstOrDefault(g => g.Name == Game);
            string culture = Config.Get("UILang", "zh-CN");
            string gameName = metadata?.DisplayNames != null && metadata.DisplayNames.TryGetValue(culture, out string name)
                ? name : Game;
            string title = string.Format((string)FindResource("Repo_NotificationTitle"), gameName);
            string message = string.Format((string)FindResource("Repo_NotificationMessage"),
                source.Modified.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            _mainWindow.ShowLanguagePackUpdate(title, message, () =>
            {
                if (_repository == source && draft == (Game, InputLanguage, OutputLanguage, OutputLanguage2)
                    && DownloadButton.IsEnabled && RefreshRepositoryStatus())
                    OpenSettingsTab(LanguagePackTab);
            });
        }

        private async void SyncButton_Click(object sender, RoutedEventArgs e)
        {
            await CheckRepositoryDateAsync();
        }

        // Capture all three selections together. LoadGameConfig replaces the config on game
        // changes, so keep this instance for catalog discovery and any follow-up requests.
        internal sealed class LanguagePackBatch : IDisposable
        {
            private readonly GameDataStorage _storage;
            private readonly string _suffix = "." + Guid.NewGuid().ToString("N");
            private readonly string _input;
            private readonly string[] _outputs;
            public string Game { get; }
            public GameConfig Config { get; }
            public string Folder { get; }
            public IReadOnlyList<(string Language, string Url, string Path)> Files { get; }

            public LanguagePackBatch(string root, string game, GameConfig config,
                params (bool Selected, string Language, bool IsInput)[] choices)
            {
                Game = game;
                Config = config ?? throw new ArgumentNullException(nameof(config));
                Folder = EnsureLanguagePackFolder(root, game);
                _storage = GameDataStorage.ForRoot(root);
                _input = choices.FirstOrDefault(choice => choice.IsInput).Language;
                _outputs = choices.Where(choice => !choice.IsInput).Select(choice => choice.Language).ToArray();
                Files = choices.Where(choice => choice.Selected)
                    .GroupBy(choice => choice.Language, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.First()).Select(choice =>
                {
                    string language = choice.Language;
                    if (string.IsNullOrWhiteSpace(language) || language.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        throw new InvalidDataException($"Invalid language code for {game}: {language}");

                    string url = HasCompleteTextMapCatalog(config)
                        ? config.TextMapFileListUrl
                        : config.GetDownloadUrl(language, choice.IsInput);
                    return (language, url, Path.Combine(Folder, $"TextMap{language}.json"));
                }).ToArray();
            }

            public string StagingPath(string destination) => destination + _suffix + ".tmp";

            private IEnumerable<string> Destinations()
            {
                foreach (var file in Files)
                {
                    yield return file.Path;
                    if (Game == "Genshin") yield return VoiceContentHelper.GetGenshinMediumFilePath(file.Path);
                }
            }

            private IEnumerable<string> DerivedCaches()
            {
                // Only invalidate generated pairs/triples involving a replaced language.
                // TextMap_Medium*, unrelated custom files and other language pairs must survive.
                var names = new HashSet<string>(Files.Select(file => Path.GetFileNameWithoutExtension(file.Path)),
                    StringComparer.OrdinalIgnoreCase);
                foreach (string path in Directory.GetFiles(Folder, "TextMap*"))
                {
                    string name = Path.GetFileName(path);
                    if (!Regex.IsMatch(name, @"^TextMap[A-Z]+(_TextMap[A-Z]+){1,2}(\.dual)?\.json(\.(search-reverse\.)?matcher\.bin)?$",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                    string[] parts = name.Split('.')[0].Split('_');
                    if (parts.Any(names.Contains) && parts.All(part => File.Exists(Path.Combine(Folder, part + ".json"))))
                        yield return path;
                }
            }

            private void ValidatePair(string input, string output)
            {
                if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(output) ||
                    input == output || !Files.Any(f => f.Language == input || f.Language == output)) return;
                string Resolve(string code)
                {
                    if (code.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        throw new InvalidDataException($"Invalid language code for {Game}: {code}");
                    string path = Path.Combine(Folder, $"TextMap{code}.json");
                    return Files.Any(f => f.Language == code) ? StagingPath(path) : path;
                }
                string left = Resolve(input), right = Resolve(output);
                // Single-language installs are allowed before the other pack arrives.
                if (File.Exists(left) && File.Exists(right) && !TextMapNormalizer.HaveCommonText(left, right))
                    throw new InvalidDataException($"No shared text IDs in {Game} ({input} → {output}). " +
                        "Download matching versions of both languages.");
            }

            public void Install(MatchSelection applied = null)
            {
                using var guard = _storage.HoldForDownload(Game);
                foreach (string path in Destinations())
                {
                    var staged = new FileInfo(StagingPath(path));
                    if (!staged.Exists || staged.Length == 0)
                        throw new InvalidDataException($"Missing or empty language pack: {path}");
                    TextMapNormalizer.RequireText(staged.FullName);
                }
                foreach (string output in _outputs) ValidatePair(_input, output);
                if (applied != null && applied.Uses(this))
                {
                    ValidatePair(applied.Input, applied.Output);
                    ValidatePair(applied.Input, applied.Second);
                }

                var changes = new List<(string Path, string Backup)>();
                try
                {
                    foreach (string path in Destinations())
                    {
                        _storage.ValidateGame(Game);
                        string backup = File.Exists(path) ? path + _suffix + ".bak" : null;
                        InstallLanguagePackFile(StagingPath(path), path, backup);
                        changes.Add((path, backup));
                    }
                    foreach (string cache in DerivedCaches())
                    {
                        _storage.ValidateGame(Game);
                        string backup = cache + _suffix + ".bak";
                        File.Move(cache, backup);
                        changes.Add((cache, backup));
                    }
                }
                catch (Exception failure)
                {
                    var errors = new List<Exception> { failure };
                    for (int index = changes.Count - 1; index >= 0; --index)
                    {
                        var change = changes[index];
                        try
                        {
                            _storage.ValidateGame(Game);
                            if (change.Backup == null) File.Delete(change.Path);
                            else InstallLanguagePackFile(change.Backup, change.Path);
                        }
                        catch (Exception rollback)
                        {
                            errors.Add(new IOException($"Could not restore {change.Path}. Backup: {change.Backup}", rollback));
                        }
                    }
                    if (errors.Count > 1)
                        throw new AggregateException("Language pack rollback failed. Check the listed files before retrying.", errors);
                    throw;
                }
                foreach (var change in changes) TryDeleteDownloadFile(change.Backup);
            }

            public void Dispose()
            {
                foreach (string path in Destinations()) TryDeleteDownloadFile(StagingPath(path));
            }
        }

        private void ShowPackStatus(string resource, params object[] args)
        {
            Status.Content = string.Format((string)FindResource(resource), args);
            if (Status.IsVisible) Status.BringIntoView();
        }

        private async void DownloadButton_Click(object sender, RoutedEventArgs e)
        {
            // Only one update can own the download progress and status controls.
            if (!DownloadButton.IsEnabled || !TryPrepareGame(Game)) return;
            string downloadGame = Game;
            DownloadButton.IsEnabled = false;
            try
            {
                var selection = (InputLanguage, OutputLanguage, OutputLanguage2);
                using var batch = new LanguagePackBatch(dataDir, Game, _currentGameConfig,
                    (DownloadInputCheckBox.IsChecked == true, InputLanguage, true),
                    (!string.IsNullOrEmpty(OutputLanguage) && DownloadOutputCheckBox.IsChecked == true, OutputLanguage, false),
                    (!string.IsNullOrEmpty(OutputLanguage2) && DownloadOutput2CheckBox.IsChecked == true, OutputLanguage2, false));
                using var guard = GameDataStorage.Current.HoldForDownload(batch.Game);
                if (batch.Files.Count == 0)
                {
                    ShowPackStatus("Pack_SelectDownload");
                    return;
                }

                string label = batch.Game + " " + string.Join(", ", batch.Files.Select(file => file.Language));
                _overlaySession.NoteLanguagePackDownloadStarted(label);
                bool installed = false;
                bool reload = false;
                try
                {
                    var silverSource = new SilverPalaceTextMapSource();
                    foreach (var file in batch.Files)
                    {
                        if (!await DownloadFileAsync(batch, file, silverSource)) return;
                    }

                    // Serialize publication with all reads that rebuild merged maps and matchers.
                    await _dataLoadLock.WaitAsync();
                    try
                    {
                        // Leave selectors editable. Their change handlers may enable
                        // Apply, but the validated pair must stay fixed until publish.
                        OutputApplyHost.IsEnabled = false;
                        var applied = _appliedMatch;
                        bool published = await ExitCoordinator.Current.PublishAsync(() =>
                        {
                            lock (TextSearchLookup.LoadLock) batch.Install(applied);
                        });
                        if (!published) return;
                        installed = true;
                        reload = _appliedMatch.Uses(batch);
                        if (reload) InvalidateMatchData();
                    }
                    catch (AggregateException)
                    {
                        if (_appliedMatch.Uses(batch)) InvalidateMatchData();
                        throw;
                    }
                    finally
                    {
                        OutputApplyHost.IsEnabled = true;
                        _dataLoadLock.Release();
                    }
                }
                finally
                {
                    _overlaySession.NoteLanguagePackDownloadFinished(label, installed);
                }

                if (await ExitCoordinator.Current.WillCloseAsync()) return;
                Status.Content = string.Format((string)FindResource("ActivityLog_Result_LanguagePackDone"), label);
                if (reload) await CheckDataAsync(true);
                if (batch.Config == _currentGameConfig && selection == (InputLanguage, OutputLanguage, OutputLanguage2))
                {
                    RefreshLanguagePackInfo();
                    CaptureDownloadSelectionBaseline();
                    UpdateDownloadSelectionsForMissingPacks();
                }
            }
            catch (Exception ex)
            {
                Logger.Log.Error(ex);
                ShowPackStatus("Pack_InstallFailed", downloadGame, ex.Message);
            }
            finally
            {
                DownloadButton.IsEnabled = true;
                RefreshRepositoryStatus();
                RefreshStorageUsage();
            }
        }

        private async void OutputConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPrepareGame(Game)) return;
            // Commit the pending game, input language and output languages in
            // one operation. Selection changes never load data on their own.
            if (!IsLanguageSelectableForGame(Game, InputLanguage))
            {
                ShowUnavailableLanguage(Game);
                return;
            }

            var selectedItems = OutputSelector.SelectedItems.Cast<string>().ToList();
            if (selectedItems.Count == 0)
            {
                ShowPackStatus("Pack_SelectOutput");
                return;
            }

            // Map UI text back to language codes
            var uiToCode = OutputLanguages;

            // Primary output
            string primaryName = selectedItems[0];
            if (!uiToCode.TryGetValue(primaryName, out var primaryCode))
            {
                ShowPackStatus("Pack_InvalidOutput");
                return;
            }

            string secondCode = null;
            if (selectedItems.Count > 1)
            {
                string secondName = selectedItems[1];
                if (!uiToCode.TryGetValue(secondName, out secondCode))
                {
                    ShowPackStatus("Pack_InvalidOutput");
                    return;
                }
            }

            OutputLanguage = primaryCode;
            OutputLanguage2 = secondCode;

            // Persist all pending selections
            Config.Set("Game", Game);
            Config.Set("Input", InputLanguage);
            Config.Set("Output", OutputLanguage);
            Config.Set("Output2", OutputLanguage2 ?? "");
            _appliedMatch = new MatchSelection(Game, InputLanguage, OutputLanguage, OutputLanguage2);
            InvalidateMatchData();
            _overlaySession.ApplyGame(Game);
            RefreshAppliedLayoutUi();

            RefreshLanguagePackInfo();
            UpdateDefaultDownloadSelections();

            // A subsequent selection change must keep Apply enabled while this load finishes.
            OutputConfirmButton.IsEnabled = false;
            await CheckDataAsync(true);
        }

        private async Task<bool> DownloadFileAsync(LanguagePackBatch batch,
            (string Language, string Url, string Path) request, SilverPalaceTextMapSource silverSource)
        {
            string gameName = batch.Game;
            GameConfig config = batch.Config;
            string language = request.Language;
            if (!IsLanguageSelectableForGame(gameName, language))
            {
                ShowUnavailableLanguage(gameName);
                return false;
            }

            bool hasFileListUrl = !string.IsNullOrWhiteSpace(config.TextMapFileListUrl);
            bool hasFileUrlTemplate = !string.IsNullOrWhiteSpace(config.TextMapFileUrlTemplate);
            if (hasFileListUrl != hasFileUrlTemplate)
            {
                ShowPackStatus("Pack_InvalidSource", gameName, language);
                return false;
            }
            bool useTextMapCatalog = hasFileListUrl && hasFileUrlTemplate;
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out Uri uri))
            {
                ShowPackStatus("Pack_InvalidSource", gameName, language);
                return false;
            }

            string fullPath = request.Path;
            int attempt = 0;
            bool success = false;

            string tmpUpdateFile = batch.StagingPath(fullPath);
            string mediumFilePath = VoiceContentHelper.GetGenshinMediumFilePath(fullPath);
            string tmpMediumFile = gameName == "Genshin" ? batch.StagingPath(mediumFilePath) : string.Empty;
            string tmpOverwriteFile = tmpUpdateFile + ".overwrite";

            while (attempt < MaxRetries && !success)
            {
                try
                {
                    GameDataStorage.Current.ValidateGame(gameName);
                    if (useTextMapCatalog)
                    {
                        await DownloadAndMergeCatalogTextMapsAsync(
                            batch, language, uri, tmpUpdateFile, tmpOverwriteFile, tmpMediumFile);
                    }
                    else if (gameName == "SilverPalace" && SilverPalaceTextMapSource.IsBuiltIn(uri, language))
                    {
                        var progress = new Progress<string>(message => Status.Content = message);
                        await silverSource.DownloadAsync(client, language, tmpUpdateFile, progress,
                            () => GameDataStorage.Current.ValidateGame(gameName));
                    }
                    else if (gameName == "SilverPalace" || gameName == "AzurPromilia")
                    {
                        await PerformDownloadAsync(uri, tmpUpdateFile);
                        await Task.Run(() =>
                        {
                            var table = StoryTextMapSource.ReadTable(tmpUpdateFile);
                            var map = StoryTextMapSource.Extract(table, gameName, language);
                            GameDataStorage.Current.ValidateGame(gameName);
                            File.WriteAllText(tmpUpdateFile, JsonConvert.SerializeObject(map));
                        });
                    }
                    else
                    {
                        await PerformDownloadAsync(uri, tmpUpdateFile);

                        if (File.Exists(tmpUpdateFile))
                        {
                            if (gameName == "Wuthering")
                            {
                                await DownloadAndMergeWutheringPartsAsync(uri, tmpUpdateFile);
                            }
                            else if (gameName == "Genshin")
                            {
                                string mediumUrl = config.GetMediumDownloadUrl(language);
                                if (!string.IsNullOrEmpty(mediumUrl) &&
                                    !string.IsNullOrEmpty(tmpMediumFile) &&
                                    Uri.TryCreate(mediumUrl, UriKind.Absolute, out Uri mediumUri))
                                {
                                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                                    {
                                        Status.Content = string.Format((string)FindResource("Pack_Downloading"), language, "Medium");
                                    });

                                    await PerformDownloadAsync(mediumUri, tmpMediumFile);
                                    TextMapNormalizer.RequireText(tmpUpdateFile);
                                    await Task.Run(() => TextMapNormalizer.MergeIdContentArrayFiles(
                                        tmpUpdateFile, new[] { tmpMediumFile }));
                                }
                            }
                            else if (gameName == "Endfield")
                            {
                                await DownloadAndMergeEndfieldChunksAsync(uri, tmpUpdateFile);
                            }
                            else if (gameName == "StarRail" && language == "KR")
                            {
                                await DownloadAndMergeStarRailKoreanPartAsync(uri, tmpUpdateFile);
                            }
                            else
                            {
                                await Task.Run(() => TextMapNormalizer.NormalizeIdContentArrayFile(tmpUpdateFile));
                            }
                        }
                    }

                    if (!File.Exists(tmpUpdateFile) || new FileInfo(tmpUpdateFile).Length == 0)
                        throw new InvalidDataException($"The {gameName} TextMap download for {language} produced no data.");
                    success = true;
                }
                catch (Exception ex)
                {
                    attempt++;
                    if (attempt >= MaxRetries)
                    {
                        Logger.Log.Error(ex);
                        ShowPackStatus("Pack_DownloadFailed", gameName, language, ex.Message);
                    }
                    else
                    {
                        await Task.Delay(2000);
                    }
                }
                finally
                {
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        DownloadProgressBar.Value = 0;
                        DownloadSpeedText.Text = "";
                    });
                }
            }

            TryDeleteDownloadFile(tmpOverwriteFile);

            return success;
        }

        internal static void InstallLanguagePackFile(string staged, string destination, string backup = null)
        {
            // Staged files are in the destination directory. Keep the installed file until
            // the replacement is ready, including when another process has the file locked.
            if (File.Exists(destination)) File.Replace(staged, destination, backup);
            else File.Move(staged, destination);
        }

        private async Task DownloadAndMergeCatalogTextMapsAsync(
            LanguagePackBatch batch,
            string language,
            Uri fileListUri,
            string mainDestinationPath,
            string overwriteDestinationPath,
            string mediumDestinationPath)
        {
            string gameName = batch.Game;
            GameConfig config = batch.Config;
            string mappedLanguage = config.GetMappedLanguage(language);
            TextMapDownloadPlan plan;
            bool isZenlessCatalog = string.Equals(
                config.RepoType, "ZenlessGitMero", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileListUri.Host, "git.mero.moe", StringComparison.OrdinalIgnoreCase);
            bool isGitLabCatalog = string.Equals(
                config.RepoType, "GitLab", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileListUri.Host, "gitlab.com", StringComparison.OrdinalIgnoreCase);
            if (isZenlessCatalog)
            {
                plan = await ZenlessTextMapSource.DiscoverAsync(
                    client, fileListUri, config.TextMapFileUrlTemplate, mappedLanguage);
            }
            else if (isGitLabCatalog)
            {
                bool includeMediumFiles = string.Equals(gameName, "Genshin", StringComparison.OrdinalIgnoreCase);
                plan = await GitLabTextMapSource.DiscoverAsync(
                    client,
                    fileListUri,
                    config.TextMapFileUrlTemplate,
                    mappedLanguage,
                    includeMediumFiles: includeMediumFiles);
            }
            else
            {
                throw new InvalidOperationException(
                    $"The TextMap catalog type '{config.RepoType}' is not supported for {gameName}.");
            }

            await DownloadAndMergeTextMapFileSetAsync(
                plan.MainFiles, mainDestinationPath, language, "TextMap");
            TextMapNormalizer.RequireText(mainDestinationPath);

            if (plan.OverlayFiles != null && plan.OverlayFiles.Count > 0)
            {
                await DownloadAndMergeTextMapFileSetAsync(
                    plan.OverlayFiles, overwriteDestinationPath, language, "Overwrite TextMap");
                await Task.Run(() => TextMapNormalizer.MergeIdContentArrayFiles(
                    mainDestinationPath, new[] { overwriteDestinationPath }));
            }

            if (plan.MediumFiles != null && plan.MediumFiles.Count > 0)
            {
                await DownloadAndMergeTextMapFileSetAsync(
                    plan.MediumFiles, mediumDestinationPath, language, "Medium TextMap");
                await Task.Run(() => TextMapNormalizer.MergeIdContentArrayFiles(
                    mainDestinationPath, new[] { mediumDestinationPath }));
            }
        }

        // Downloads can outlive the game selection in the settings window.
        private static void ValidateDownloadPath(string path)
        {
            var folder = new FileInfo(path).Directory;
            GameDataStorage.ForRoot(folder.Parent.FullName).ValidateGame(folder.Name);
        }

        private static void TryDeleteDownloadFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
            try
            {
                ValidateDownloadPath(filePath);
                File.Delete(filePath);
            }
            catch (Exception ex)
            {
                Logger.Log.Error($"Failed to delete temporary download file {filePath}: {ex.Message}");
            }
        }

        private async Task DownloadAndMergeTextMapFileSetAsync(
            IReadOnlyList<Uri> partUris,
            string destinationPath,
            string language,
            string resourceName,
            Uri alreadyDownloadedPrimaryUri = null,
            bool allowEmptyPatches = false,
            IReadOnlyList<int> expectedCounts = null)
        {
            if (partUris == null || partUris.Count == 0)
            {
                throw new InvalidOperationException($"No {resourceName} files were discovered for {language}.");
            }

            int primaryIndex = 0;
            if (alreadyDownloadedPrimaryUri != null)
            {
                primaryIndex = IndexOfUri(partUris, alreadyDownloadedPrimaryUri);
                if (primaryIndex < 0)
                {
                    throw new InvalidOperationException(
                        $"The discovered {resourceName} file set for {language} does not contain the downloaded primary file.");
                }
                if (primaryIndex != 0)
                {
                    throw new InvalidOperationException(
                        $"The configured primary {resourceName} file for {language} is not the first part in the discovered set.");
                }
            }

            if (alreadyDownloadedPrimaryUri == null)
            {
                await PerformDownloadAsync(partUris[0], destinationPath);
            }

            var additionalUris = partUris
                .Where((uri, index) => index != primaryIndex)
                .ToList();
            var overlayPaths = new List<string>(additionalUris.Count);
            try
            {
                for (int index = 0; index < additionalUris.Count; index++)
                {
                    string partPath = destinationPath + $".part{index + 1}";
                    overlayPaths.Add(partPath);

                    int partNumber = index + 2;
                    int totalParts = additionalUris.Count + 1;
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        Status.Content = string.Format((string)FindResource("Pack_Downloading"), language, resourceName)
                            + $" ({partNumber}/{totalParts})";
                    });
                    await PerformDownloadAsync(additionalUris[index], partPath);
                }

                if (overlayPaths.Count > 0 || expectedCounts != null)
                {
                    await Task.Run(() => TextMapNormalizer.MergeIdContentArrayFiles(
                        destinationPath, overlayPaths, allowEmptyPatches, expectedCounts));
                }
                else
                {
                    await Task.Run(() => TextMapNormalizer.NormalizeIdContentArrayFile(destinationPath));
                }
            }
            finally
            {
                foreach (string overlayPath in overlayPaths)
                {
                    TryDeleteDownloadFile(overlayPath);
                }
            }
        }

        private static int IndexOfUri(IReadOnlyList<Uri> uris, Uri target)
        {
            for (int index = 0; index < uris.Count; index++)
            {
                if (string.Equals(
                    uris[index].AbsoluteUri, target.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
                {
                    return index;
                }
            }
            return -1;
        }

        private async Task DownloadAndMergeStarRailKoreanPartAsync(Uri firstPartUri, string destinationPath)
        {
            string firstPartUrl = firstPartUri.AbsoluteUri;
            if (!firstPartUrl.Contains("TextMapKR_0.json"))
            {
                throw new InvalidOperationException("Unexpected Star Rail Korean TextMap URL.");
            }

            string secondPartUrl = firstPartUrl.Replace("TextMapKR_0.json", "TextMapKR_1.json");
            await DownloadAndMergeTextMapFileSetAsync(
                new[] { firstPartUri, new Uri(secondPartUrl) },
                destinationPath,
                "KR",
                "TextMap",
                firstPartUri);
        }

        private async Task DownloadAndMergeWutheringPartsAsync(Uri mainPartUri, string destinationPath)
        {
            if (!WutheringTextMapSource.TryCreateDirectoryApiUri(mainPartUri, out Uri directoryApiUri))
            {
                await Task.Run(() => TextMapNormalizer.NormalizeIdContentArrayFile(destinationPath));
                return;
            }

            string directoryJson;
            using (var request = new HttpRequestMessage(HttpMethod.Get, directoryApiUri))
            {
                request.Headers.UserAgent.ParseAdd("GI-Subtitles/1.6");
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using (HttpResponseMessage response = await client.SendAsync(request))
                {
                    response.EnsureSuccessStatusCode();
                    directoryJson = await response.Content.ReadAsStringAsync();
                }
            }

            IReadOnlyList<Uri> partUris = WutheringTextMapSource.ParsePartUris(
                mainPartUri, directoryJson);
            // multi_text is required. A later multi_text_* patch may have
            // no changes for this language, unlike a required numbered shard.
            await DownloadAndMergeTextMapFileSetAsync(
                partUris, destinationPath, "Wuthering", "TextMap", mainPartUri, allowEmptyPatches: true);
        }

        private async Task DownloadAndMergeEndfieldChunksAsync(Uri firstChunkUri, string destinationPath)
        {
            if (!EndfieldTextMapSource.TryCreateManifestUri(firstChunkUri, out Uri manifestUri))
            {
                await Task.Run(() => TextMapNormalizer.NormalizeIdContentArrayFile(destinationPath));
                return;
            }

            string manifestJson;
            using (var request = new HttpRequestMessage(HttpMethod.Get, manifestUri))
            {
                request.Headers.UserAgent.ParseAdd("GI-Subtitles/1.6");
                using (HttpResponseMessage response = await client.SendAsync(request))
                {
                    response.EnsureSuccessStatusCode();
                    manifestJson = await response.Content.ReadAsStringAsync();
                }
            }

            IReadOnlyList<Uri> chunkUris = EndfieldTextMapSource.ParseChunkUris(
                firstChunkUri, manifestJson, out var expectedCounts);
            await DownloadAndMergeTextMapFileSetAsync(
                chunkUris, destinationPath, "Endfield", "TextMap", firstChunkUri, expectedCounts: expectedCounts);
        }

        private async Task PerformDownloadAsync(Uri uri, string destinationPath)
        {
            Logger.Log.Info($"Starting download from {uri.AbsoluteUri} to {destinationPath}");
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                // Add Referrer based on the host to avoid some 403/Forbidden errors
                if (uri.Host.Contains("gitlab.com"))
                {
                    request.Headers.Referrer = new Uri("https://gitlab.com/");
                }
                else if (uri.Host.Contains("github.com"))
                {
                    request.Headers.Referrer = new Uri("https://github.com/");
                }

                sw.Restart();
                try
                {
                    using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
                    {
                        Logger.Log.Info($"Download response: {response.StatusCode} for {uri.AbsoluteUri}");
                        response.EnsureSuccessStatusCode();

                        long? totalBytes = response.Content.Headers.ContentLength;
                        long existingLength = 0;

                        using var contentStream = await response.Content.ReadAsStreamAsync();
                        ValidateDownloadPath(destinationPath);
                        using (Stream fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true))
                        {
                            byte[] buffer = new byte[8192];
                            int bytesRead;
                            while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                            {
                                await fileStream.WriteAsync(buffer, 0, bytesRead);
                                existingLength += bytesRead;

                                if (totalBytes.HasValue)
                                {
                                    double progressPercentage = (double)existingLength / totalBytes.Value * 100;
                                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                                    {
                                        DownloadProgressBar.Value = progressPercentage;
                                    });
                                }

                                double speed = existingLength / 1024d / sw.Elapsed.TotalSeconds;
                                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                                {
                                    DownloadSpeedText.Text = $"{speed:0.00} KB/s";
                                });
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log.Error($"Download failed for {uri.AbsoluteUri}: {ex.Message}");
                    throw;
                }
                sw.Stop();
            }
        }

        private async void RestartButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ReadyForRestart()) return;
            try
            {
                await ExitCoordinator.Current.RequestAsync(() =>
                    Process.Start(Assembly.GetEntryAssembly().Location, "Restart"));
            }
            catch (Exception ex)
            {
                Logger.Log.Error(ex);
                System.Windows.MessageBox.Show(this, ex.Message);
            }
        }

        private bool TryPrepareGame(string name)
        {
            try
            {
                GameDataStorage.Current.EnsureGame(name);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log.Error(ex);
                System.Windows.MessageBox.Show(this, string.Format((string)FindResource("Storage_Error"), ex.Message),
                    (string)FindResource("Storage_Title"), MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private bool _readingStorage, _storageRefreshPending;

        private void StorageSummary_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(bool)e.NewValue) return;
            RefreshLanguagePackInfo();
            RefreshStorageUsage();
        }

        private void RefreshStorage_Click(object sender, RoutedEventArgs e)
        {
            RefreshLanguagePackInfo();
            RefreshStorageUsage();
        }

        // Coalesce requests from a game switch, a download and a cache rebuild.
        // Never publish a result for an earlier game or a hidden tab.
        private async void RefreshStorageUsage()
        {
            if (StorageSummary?.IsVisible != true || _supportedGames.Count == 0) return;
            _storageRefreshPending = true;
            if (_readingStorage)
            {
                StorageSummary.ShowLoading(Game);
                return;
            }
            _readingStorage = true;
            try
            {
                while (_storageRefreshPending && StorageSummary.IsVisible)
                {
                    _storageRefreshPending = false;
                    string selected = Game;
                    string label = selected;
                    try
                    {
                        string culture = Config.Get("UILang", "zh-CN");
                        var names = _supportedGames.ToDictionary(g => g.Name, g =>
                            g.DisplayNames != null && g.DisplayNames.TryGetValue(culture, out string name)
                                ? name : g.Name, StringComparer.OrdinalIgnoreCase);
                        if (names.TryGetValue(selected, out string display)) label = display;
                        StorageSummary.ShowLoading(label);
                        string[] games = GameCatalog.Directories(_supportedGames, _appliedMatch.Game);
                        var usage = await Task.Run(() => GameDataStorage.Current.ReadUsage(games));
                        if (!_storageRefreshPending && StorageSummary.IsVisible)
                            StorageSummary.ShowUsage(usage, selected, names);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log.Error(ex);
                        if (!_storageRefreshPending && StorageSummary.IsVisible)
                            StorageSummary.ShowError(label, string.Format((string)FindResource("Storage_Error"), ex.Message));
                    }
                }
            }
            finally { _readingStorage = false; }
        }

        private bool ReadyForRestart()
        {
            if (ExitCoordinator.Current.ExitRequested) return false;
            if (!DownloadButton.IsEnabled || _dataLoadLock.CurrentCount == 0 || TextSearchLookup.IsLoading)
            {
                System.Windows.MessageBox.Show(this, (string)FindResource("Storage_Busy"));
                return false;
            }
            return true;
        }

        private async void GameStorage_Click(object sender, RoutedEventArgs e)
        {
            if (!ReadyForRestart()) return;
            var games = GameCatalog.Directories(_supportedGames, _appliedMatch.Game);
            var dialog = new GameStorageWindow(GameDataStorage.Current, games) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            // The next start owns the recorded migration even if automatic
            // restart fails. Do not resume work against the previous location.
            await ExitCoordinator.Current.RequestAsync(() =>
            {
                try { Process.Start(Assembly.GetEntryAssembly().Location, "Restart"); }
                catch (Exception ex)
                {
                    Logger.Log.Error(ex);
                    System.Windows.MessageBox.Show(this, string.Format((string)FindResource("Storage_RestartFailed"), ex.Message));
                }
            });
        }

        public static PaddleOCREngine LoadEngine(
            string input,
            string modelVersion = "V6",
            OCRExecutionProvider executionProvider = OCRExecutionProvider.Auto)
        {
            if (!string.Equals(modelVersion, "V6", StringComparison.OrdinalIgnoreCase))
            {
                throw new NotSupportedException(
                    $"OCR model version '{modelVersion}' is no longer included. PP-OCRv6 tiny is required.");
            }

            OCRParameter oCRParameter = new OCRParameter
            {
                cpu_math_library_num_threads = 3,//Prediction concurrent thread count
                enable_mkldnn = true,//If you deploy on the web, it is recommended to set this value to 0, otherwise it will error. If the memory is used very large, it is recommended to set this value to 0.
                use_angle_cls = false,//Whether to enable direction detection, used to detect 180 degree rotation
                det_db_score_mode = false,//Whether to use multiple segments, that is, whether the text area is used with multiple segments or with rectangles,
                max_side_len = 960,
                execution_provider = executionProvider
            };

            try
            {
                return new PaddleOCREngine(CreateModelConfig(input), oCRParameter);
            }
            catch (Exception ex)
            {
                Logger.Log.Error($"Error loading OCR engine: {ex}");
                throw new Exception("Failed to load OCR engine.", ex);
            }
        }

        private static OCRModelConfig CreateModelConfig(string input)
        {
            string root = System.IO.Path.GetDirectoryName(typeof(OCRModelConfig).Assembly.Location);
            string modelRoot = Path.Combine(root, "inference");
            var config = new OCRModelConfig
            {
                det_infer = Path.Combine(
                modelRoot,
                @"Det\V6\PP-OCRv6_tiny_det_infer\slim.onnx")
            };

            // PP-OCRv6 tiny is used for Chinese and English, including CHT;
            // it intentionally excludes Japanese. Keep its faster detector
            // and use only the dedicated V4 Japanese recognizer for JP.
            if (input == "JP")
            {
                config.rec_infer = Path.Combine(
                    modelRoot,
                    @"Rec\V4\jp_PP-OCRv4_mobile_rec_infer\slim.onnx");
                config.keys = Path.Combine(
                    modelRoot,
                    @"Rec\V4\jp_PP-OCRv4_mobile_rec_infer\dict.txt");
                config.model_version = "V6-Tiny-Det+V4-JP-Rec";
            }
            else
            {
                config.rec_infer = Path.Combine(
                    modelRoot,
                    @"Rec\V6\PP-OCRv6_tiny_rec_infer\slim.onnx");
                config.keys = null;
                config.model_version = "V6";
            }

            return config;
        }
        private void TestButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsToolDataReady)
            {
                System.Windows.MessageBox.Show((string)FindResource("AutoRecognition_Data"));
                return;
            }
            string testFile = _currentGameConfig?.TestFile ?? (InputLanguage + ".jpg");
            string report = "";
            try
            {
                if (bitmap != null)
                {
                    OCRResult ocrResult = engine.DetectText(bitmap);
                    string ocrText = ocrResult.Text;
                    string res = Matcher.FindClosestMatch(ocrText, out string key);
                    report = $"OCR: {ocrText}\nMatch: {key}\nTranslate: {res}";
                }
                else
                {
                    using (Bitmap target = (Bitmap)Bitmap.FromFile(testFile))
                    {
                        OCRResult ocrResult = engine.DetectText(target);
                        string ocrText = ocrResult.Text;
                        string res = Matcher.FindClosestMatch(ocrText, out string key);
                        report = $"OCR: {ocrText}\nMatch: {key}\nTranslate: {res}";
                    }
                }
            }
            catch (Exception ex)
            {
                report = ex.Message;
            }
            System.Windows.MessageBox.Show(report);
        }

        public void SetImage(Bitmap bitmap)
        {
            if (bitmap == null)
            {
                throw new ArgumentNullException(nameof(bitmap));
            }

            BitmapImage bitmapImage;
            using (MemoryStream ms = new MemoryStream())
            {
                bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Position = 0;

                bitmapImage = new BitmapImage();
                bitmapImage.BeginInit();
                bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                bitmapImage.UriSource = null;
                bitmapImage.StreamSource = ms;
                bitmapImage.EndInit();
                bitmapImage.Freeze(); // Freeze, so it can be used in multiple threads
            }

            Bitmap replacement = (Bitmap)bitmap.Clone();
            ReplaceStoredBitmap(ref this.bitmap, replacement);

            // Set the Source property of the Image control
            Capture.Source = bitmapImage;
        }

        internal static void ReplaceStoredBitmap(ref Bitmap current, Bitmap replacement)
        {
            if (ReferenceEquals(current, replacement))
            {
                return;
            }

            current?.Dispose();
            current = replacement;
        }

        private void RegionButton_Click(object sender, RoutedEventArgs e)
        {
            PaddleOCREngine regionEngine;
            try { regionEngine = _models.Get(_appliedMatch.Input).Engine; }
            catch (Exception ex)
            {
                Logger.Log.Error(ex);
                System.Windows.MessageBox.Show(ex.GetBaseException().Message);
                return;
            }

            int idx = 0;
            string configRegion = Config.Get<string>("Region");
            Logger.Log.Debug($"Config Region: {configRegion}");
            foreach (var screen in Screen.AllScreens)
            {
                Logger.Log.Debug($"Capturing screen {idx}: {screen.DeviceName}");
                Logger.Log.Debug($"Bounds: {screen.Bounds.Width}x{screen.Bounds.Height} at {screen.Bounds.Location}");

                // Use 'using' to ensure resources are properly disposed
                using (Bitmap bitmap = new Bitmap(screen.Bounds.Width, screen.Bounds.Height))
                {
                    // Create a Graphics object from the bitmap
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        // Copy the screen contents to the bitmap
                        g.CopyFromScreen(screen.Bounds.Location, System.Drawing.Point.Empty, screen.Bounds.Size);
                    }

                    try
                    {
                        _mainWindow?.FilterDebugOverlayFromCapture(bitmap, screen.Bounds);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Logger.Log.Warn($"Skipping OCR for screen {screen.DeviceName} because debug overlay masking is unavailable: {ex.Message}");
                        continue;
                    }

                    // Now save the bitmap, which contains the screenshot
                    bitmap.Save($"{idx}.png", System.Drawing.Imaging.ImageFormat.Png);
                    if (bitmap == null)
                    {
                        continue;
                    }
                    var res = regionEngine.DetectText(bitmap);
                    foreach (var i in res.TextBlocks)
                    {
                        Logger.Log.Debug(i);
                        Logger.Log.Debug($"Region:\"{i.BoxPoints[0].X - 400},{i.BoxPoints[0].Y - 20},{i.BoxPoints[1].X - i.BoxPoints[0].X + 800},{i.BoxPoints[2].Y - i.BoxPoints[0].Y + 40}\"");
                    }
                }
                idx++;
            }
            System.Windows.MessageBox.Show("Finished");
        }

        private void OpenAppDataFolder_Click(object sender, RoutedEventArgs e)
        {
            string dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GI-Subtitles");

            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            // Directly open the explorer and locate to the directory
            Process.Start("explorer.exe", dir);
        }

        private void OpenActivityLog_Click(object sender, RoutedEventArgs e)
        {
            OpenActivityLogRequested?.Invoke(this, EventArgs.Empty);
        }

        private void ConvertButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsToolDataReady)
            {
                System.Windows.MessageBox.Show((string)FindResource("AutoRecognition_Data"));
                return;
            }
            var processor = new SrtProcessor(contentDict);
            var matcher = Matcher;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Subtitle file|*.srt|All files|*.*",
                Multiselect = true,
                Title = "Select the SRT file to convert"
            };

            if (dialog.ShowDialog() == true)
            {
                int successCount = 0;
                int failCount = 0;
                var errors = new List<string>();

                foreach (var file in dialog.FileNames)
                {
                    try
                    {
                        // Skip the file that has already been converted
                        if (file.EndsWith(".convert.srt", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var subtitles = processor.ReadSrtFile(file);
                        var processedSubtitles = processor.ProcessSubtitles(matcher, subtitles);

                        // Output the file to the same directory, add the .convert suffix to the file name
                        string outputPath = Path.Combine(
                            Path.GetDirectoryName(file),
                            Path.GetFileNameWithoutExtension(file) + ".convert.srt"
                        );

                        processor.WriteSrtFile(outputPath, processedSubtitles);
                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        failCount++;
                        errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                    }
                }

                // Display the conversion result
                string message = $"Conversion completed!\nSuccess: {successCount} files";
                if (failCount > 0)
                {
                    message += $"\nFailed: {failCount} files";
                    if (errors.Count > 0)
                    {
                        message += "\n\nError details:\n" + string.Join("\n", errors.Take(5));
                        if (errors.Count > 5)
                        {
                            message += $"\n... there are {errors.Count - 5} errors";
                        }
                    }
                }
                System.Windows.MessageBox.Show(message, "Conversion result", MessageBoxButton.OK,
                    failCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
        }

        private void VideoButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsToolDataReady)
            {
                // Ensure dictionary is loaded before opening video window
                System.Windows.MessageBox.Show("Please load/check data in the current window first, so that the translation dictionary can be built before opening the video extraction window.", "Note",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var video = new Video(engine, Matcher);
            this.Close();
            video.ShowDialog();
        }

        // Modify the InitializeHotkeys method
        public void InitializeHotkeys(bool reset = false)
        {
            // Load the hotkeys from the settings
            var settings = reset ? HotkeySettingsManager.GetDefaultSettings() : HotkeySettingsManager.LoadSettings();

            // Create the available key list (A-Z)
            var availableKeys = Enumerable.Range(65, 26).Select(c => (char)c).ToList();

            // Initialize the hotkey collection, prefer localized descriptions by Id
            _hotkeys = new ObservableCollection<HotkeyViewModel>(
                settings.Hotkeys.Select(h =>
                {
                    string localizedDescription = null;
                    try
                    {
                        var key = $"Hotkey_{h.Id}_Description";
                        localizedDescription = System.Windows.Application.Current?
                            .TryFindResource(key) as string;
                    }
                    catch
                    {
                        // ignore and fallback
                    }

                    return new HotkeyViewModel
                    {
                        Id = h.Id,
                        Description = string.IsNullOrEmpty(localizedDescription) ? h.Description : localizedDescription,
                        IsCtrl = h.IsCtrl,
                        IsAlt = h.IsAlt,
                        IsShift = h.IsShift,
                        SelectedKey = h.SelectedKey,
                        AvailableKeys = availableKeys
                    };
                })
            );

            // In some design-time or early-initialization scenarios, the ListView
            // may not yet be created; guard against null to avoid crashes.
            if (hotkeyListView != null)
            {
                hotkeyListView.ItemsSource = _hotkeys;
            }
        }

        // Modify the SaveButton_Click method, add the function to save to the file
        private bool TrySaveHotkeys(HotkeySettings settings)
        {
            try
            {
                HotkeySettingsManager.SaveSettings(settings);
                return true;
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(ex.Message, "Cannot save hotkey settings", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var hotkey in _hotkeys)
            {
                if (!hotkey.IsCtrl && !hotkey.IsShift && !hotkey.IsAlt)
                {
                    System.Windows.MessageBox.Show($"The hotkey \"{hotkey.Description}\" must contain Ctrl, Alt or Shift.",
                                    "Invalid hotkey", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                // Ensure the selected key is A-Z (defensive check)
                if (!char.IsLetter(hotkey.SelectedKey) || hotkey.SelectedKey < 'A' || hotkey.SelectedKey > 'Z')
                {
                    System.Windows.MessageBox.Show($"The hotkey \"{hotkey.Description}\" must select a letter between A-Z.",
                                    "Invalid key", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
            }

            // Check for duplicates
            var hotkeyTexts = _hotkeys.Select(h => h.GetHotkeyText()).ToList();
            if (hotkeyTexts.GroupBy(t => t).Any(g => g.Count() > 1))
            {
                System.Windows.MessageBox.Show("Duplicate hotkey combinations found, please modify and save again.",
                                "Duplicate hotkeys", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // Save the settings
            var settings = new HotkeySettings
            {
                Hotkeys = _hotkeys.Select(h => new HotkeyData
                {
                    Id = h.Id,
                    Description = h.Description,
                    IsCtrl = h.IsCtrl,
                    IsAlt = h.IsAlt,
                    IsShift = h.IsShift,
                    SelectedKey = h.SelectedKey
                }).ToList()
            };

            if (!TrySaveHotkeys(settings)) return;
            RegisterAllHotkeys();

            System.Windows.MessageBox.Show("Hotkey settings saved.", "Save successful",
                            MessageBoxButton.OK, MessageBoxImage.Information);

            foreach (var hotkey in _hotkeys)
            {
                hotkey.IsEditing = false;
            }
        }
        public void InitializeKey(IntPtr handle)
        {
            Console.WriteLine("OnSourceInitialized");
            _windowHandle = handle;
            RegisterAllHotkeys();
        }


        private void HandleHotkeyPress(int hotkeyId)
        {
            var hotkey = _hotkeys.FirstOrDefault(h => h.Id == hotkeyId);
            if (hotkey != null)
            {
                System.Windows.MessageBox.Show($"Triggered hotkey: {hotkey.Description}\nCombination key: {hotkey.GetHotkeyText()}",
                                "Hotkey triggered", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void RegisterAllHotkeys()
        {
            // First unregister all hotkeys
            UnregisterAllHotkeys();

            // Register all hotkeys
            foreach (var hotkey in _hotkeys)
            {
                RegisterHotkey(hotkey);
            }
        }

        // Add this helper method to your class
        private uint GetVirtualKeyFromChar(char c)
        {
            // For letter characters, directly convert to the corresponding virtual key code
            if (char.IsLetter(c))
            {
                // The virtual key code for letters is the ASCII value (A=65, B=66, ..., Z=90)
                return (uint)char.ToUpper(c);
            }

            return 0;
        }

        private void RegisterHotkey(HotkeyViewModel hotkey)
        {
            uint modifiers = 0;
            if (hotkey.IsCtrl) modifiers |= MOD_CTRL;
            if (hotkey.IsAlt) modifiers |= 0x0001;
            if (hotkey.Id == HotkeySettingsManager.FavoriteId) modifiers |= 0x4000; // MOD_NOREPEAT
            if (hotkey.IsShift) modifiers |= MOD_SHIFT;

            // Use this custom conversion method
            uint virtualKey = GetVirtualKeyFromChar(hotkey.SelectedKey);



            if (!RegisterHotKey(_windowHandle, hotkey.Id, modifiers, virtualKey))
            {
                // Registration failed, possibly because of hotkey conflict
                System.Windows.MessageBox.Show($"Failed to register hotkey {hotkey.GetHotkeyText()}\nMay be conflicts with other applications.",
                                "Registration failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        public void UnregisterAllHotkeys()
        {
            foreach (var hotkey in _hotkeys)
            {
                UnregisterHotKey(_windowHandle, hotkey.Id);
            }
        }


        private void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (System.Windows.MessageBox.Show("Are you sure you want to restore the default hotkey settings?", "Confirm restore default",
                               MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                if (!TrySaveHotkeys(HotkeySettingsManager.GetDefaultSettings())) return;
                InitializeHotkeys(reset: true);
                RegisterAllHotkeys();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);

        }

        private void AutoStartCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            bool enabled = AutoStartCheckBox.IsChecked == true;
            Config.Set("AutoStart", enabled);
            notifyIcon?.SetAutoStart(enabled);
        }

        private void UrlTextBox_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is System.Windows.Controls.TextBox textBox && !string.IsNullOrWhiteSpace(textBox.Text))
            {
                try
                {
                    System.Windows.Clipboard.SetText(textBox.Text);
                    Status.Content = FindResource("Pack_Copied");
                }
                catch (Exception ex)
                {
                    Status.Content = FindResource("Pack_CopyFailed");
                    Logger.Log.Error($"Failed to copy URL to clipboard: {ex.Message}");
                }
            }
        }

        // Override the closing event
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!REAL_CLOSE)
            {
                // Cancel the default close behavior
                e.Cancel = true;
                // Change to hide the window
                this.Hide();
            }
            base.OnClosing(e);
        }

        // Provide a method to manually close the window (e.g. when the program exits)
        public void RealClose(bool disposeEngine = true)
        {
            REAL_CLOSE = true;
            if (disposeEngine)
            {
                try
                {
                    _models.Dispose();
                }
                catch
                {

                }
            }
            bitmap?.Dispose();
            bitmap = null;
            this.Close();
        }

        private void PlayVoiceCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiLangInitialized)
            {
                return;
            }
            bool enabled = PlayVoiceCheckBox.IsChecked == true;
            Config.Set("PlayVoice", enabled);
            if (!enabled)
            {
                _mainWindow?.StopAudio();
            }
            if (string.IsNullOrEmpty(Config.Get<string>("Server")))
            {
                Config.Set("Server", "https://mp3.2langs.com/download");
                Config.Set("Token", "ENGI");
            }
        }

        private void LogDenoiseCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiLangInitialized)
            {
                return;
            }

            Config.Set("LogDenoise", LogDenoiseCheckBox.IsChecked == true);
            LogDenoiseChanged?.Invoke(this, EventArgs.Empty);
        }

        private void CpuDiagnosticsCheckBox_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.CpuDiagnosticsEnabled = CpuDiagnosticsCheckBox.IsChecked == true;
        }

        private void DebugSamplingOverlayCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_mainWindow != null)
            {
                _mainWindow.SetDebugSamplingOverlayEnabled(DebugSamplingOverlayCheckBox.IsChecked == true);
            }
        }

        private void MainWindow_DebugSamplingOverlayEnabledChanged(object sender, EventArgs e)
        {
            if (DebugSamplingOverlayCheckBox == null)
            {
                return;
            }

            Action updateCheckBox = () =>
            {
                bool enabled = _mainWindow.DebugSamplingOverlayEnabled;
                if (DebugSamplingOverlayCheckBox.IsChecked != enabled)
                {
                    DebugSamplingOverlayCheckBox.IsChecked = enabled;
                }
            };

            if (Dispatcher.CheckAccess())
            {
                updateCheckBox();
            }
            else
            {
                Dispatcher.BeginInvoke(updateCheckBox);
            }
        }

        private void TestVoice_Click(object sender, RoutedEventArgs e)
        {
            Logger.Log.Info("[VoiceTest] settings button clicked.");
            if (VoiceTestStatus != null)
            {
                VoiceTestStatus.Text = TryFindResource("VoiceTest_InProgress") as string
                    ?? "正在测试配音…";
                VoiceTestStatus.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
            }

            if (_mainWindow != null)
            {
                Logger.Log.Info("[VoiceTest] dispatching request to main window.");
                _mainWindow.PlayVoiceTest((success, reason) =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (VoiceTestStatus == null)
                        {
                            return;
                        }

                        if (success)
                        {
                            Logger.Log.Info("[VoiceTest] playback initialization reported success.");
                            VoiceTestStatus.Text = TryFindResource("VoiceTest_Playing") as string
                                ?? "测试配音已开始播放。";
                            VoiceTestStatus.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
                            return;
                        }

                        if (reason == "not-found")
                        {
                            Logger.Log.Warn("[VoiceTest] server reported that the test audio was not found.");
                            VoiceTestStatus.Text = TryFindResource("VoiceTest_NotFound") as string
                                ?? "未找到测试配音：本地缓存不存在，服务器也没有返回音频。";
                        }
                        else if (reason == "superseded")
                        {
                            Logger.Log.Warn("[VoiceTest] request was superseded by another voice request.");
                            VoiceTestStatus.Text = TryFindResource("VoiceTest_Superseded") as string
                                ?? "测试配音被新的配音请求替换，请暂停识别后重试。";
                        }
                        else
                        {
                            Logger.Log.Warn($"[VoiceTest] playback failed: {reason ?? "unknown error"}");
                            string format = TryFindResource("VoiceTest_Failed") as string
                                ?? "测试配音失败：{0}";
                            VoiceTestStatus.Text = string.Format(format, reason ?? "未知错误");
                        }

                        VoiceTestStatus.Foreground = (System.Windows.Media.Brush)FindResource("WarningBorderBrush");
                    }));
                });
                return;
            }

            Logger.Log.Error("[VoiceTest] main window reference is unavailable.");
            if (VoiceTestStatus != null)
            {
                VoiceTestStatus.Text = TryFindResource("VoiceTest_Failed") as string
                    ?? "测试配音失败：无法连接到主窗口。";
                VoiceTestStatus.Foreground = (System.Windows.Media.Brush)FindResource("WarningBorderBrush");
            }
        }

        private void RecognizeDarkScreenSubtitlesCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiLangInitialized || _syncingLayoutUi)
            {
                return;
            }

            _overlaySession.SetDarkScreenScan(RecognizeDarkScreenSubtitlesCheckBox.IsChecked == true);
            RefreshExtraPathDisplayRows();
        }

        private void SubtitleBackgroundCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiLangInitialized || _subtitleStyleInitializing)
            {
                return;
            }

            bool enabled = SubtitleBackgroundCheckBox.IsChecked == true;
            Config.Set("SubtitleBackgroundEnabled", enabled);
            _mainWindow.ApplySubtitleBackgroundSetting();
            UpdateSubtitleStylePreviewBackground();
        }

        private void InitializeSubtitleBackgroundChoices()
        {
            if (!Config.Contains("SubtitleBackgroundColor"))
            {
                Config.Set("SubtitleBackgroundColor", "#000000");
            }
            if (!Config.Contains("SubtitleBackgroundOpacity"))
            {
                Config.Set("SubtitleBackgroundOpacity", 50);
            }
            SubtitleBackgroundColorComboBox.Items.Clear();
            AddSubtitleBackgroundChoice("SubtitleStyle_Background_Black", "#000000");
            AddSubtitleBackgroundChoice("SubtitleStyle_Background_Charcoal", "#202124");
            AddSubtitleBackgroundChoice("SubtitleStyle_Background_Navy", "#101B2A");
            AddSubtitleBackgroundChoice("SubtitleStyle_Background_Warm", "#30241C");

            string savedColor = Config.Get("SubtitleBackgroundColor", "#000000");
            var selected = SubtitleBackgroundColorComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, savedColor, StringComparison.OrdinalIgnoreCase));
            if (selected == null)
            {
                Logger.Log.Error($"Saved subtitle background color '{savedColor}' is not one of the available presets. Resetting it to black.");
                selected = SubtitleBackgroundColorComboBox.Items.OfType<ComboBoxItem>().First();
                Config.Set("SubtitleBackgroundColor", "#000000");
            }
            SubtitleBackgroundColorComboBox.SelectedItem = selected;
            SubtitleBackgroundOpacityValue.Text = $"{(int)SubtitleBackgroundOpacitySlider.Value}%";
        }

        private void AddSubtitleBackgroundChoice(string resourceKey, string color)
        {
            SubtitleBackgroundColorComboBox.Items.Add(new ComboBoxItem
            {
                Content = TryFindResource(resourceKey) as string ?? color,
                Tag = color
            });
        }

        private void UpdateSubtitleStylePreviewBackground()
        {
            var selected = SubtitleBackgroundColorComboBox?.SelectedItem as ComboBoxItem;
            string hex = selected?.Tag as string ?? Config.Get("SubtitleBackgroundColor", "#000000");
            if (!App.TryParseSubtitleColor(hex, out var color))
            {
                Logger.Log.Error($"Subtitle background preview color '{hex}' is invalid; using black.");
                color = Colors.Black;
            }
            byte alpha = (byte)Math.Round(255 * Math.Max(0, Math.Min(100, Config.Get("SubtitleBackgroundOpacity", 50))) / 100.0);
            SubtitleStylePreview.Background = SubtitleBackgroundCheckBox.IsChecked == true
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, color.R, color.G, color.B))
                : System.Windows.Media.Brushes.Transparent;
            UpdateSubtitleLayoutPreview();
        }

        private void SubtitleBackgroundColorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ComboBoxItem selected = SubtitleBackgroundColorComboBox.SelectedItem as ComboBoxItem;
            if (_subtitleStyleInitializing || selected == null)
            {
                return;
            }

            Config.Set("SubtitleBackgroundColor", selected.Tag as string);
            _mainWindow.ApplySubtitleBackgroundSetting();
            UpdateSubtitleStylePreviewBackground();
        }

        private void SubtitleBackgroundOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_subtitleStyleInitializing || SubtitleBackgroundOpacityValue == null)
            {
                return;
            }

            int opacity = (int)Math.Round(e.NewValue);
            SubtitleBackgroundOpacityValue.Text = $"{opacity}%";
            Config.Set("SubtitleBackgroundOpacity", opacity);
            _mainWindow.ApplySubtitleBackgroundSetting();
            UpdateSubtitleStylePreviewBackground();
        }

        private void SubtitleFontComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            System.Windows.Media.FontFamily font = SubtitleFontComboBox.SelectedItem as System.Windows.Media.FontFamily;
            if (_subtitleStyleInitializing || font == null)
            {
                return;
            }

            Config.Set("Font", font.Source);
            App.ApplySubtitleFont(font.Source);
            SubtitleStylePreview.FontFamily = font;
            UpdateSubtitleLayoutPreview();
        }

        private void SubtitleSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_uiLangInitialized || SubtitleSizeValue == null || SubtitleStylePreview == null)
            {
                return;
            }

            int size = (int)Math.Round(e.NewValue);
            SubtitleSizeValue.Text = size.ToString();
            SubtitleStylePreview.FontSize = size;
            Config.Set("Size", size);
            _mainWindow.ApplySubtitleSize(size);
            UpdateSubtitleLayoutPreview();
        }

        private void SubtitleOutlineCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiLangInitialized)
            {
                return;
            }

            bool enabled = SubtitleOutlineCheckBox.IsChecked == true;
            Config.Set("SubtitleOutlineEnabled", enabled);
            _mainWindow.ApplySubtitleOutlineSetting();
            SubtitleStylePreview.Effect = enabled
                ? new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    Opacity = 0.85,
                    BlurRadius = 3,
                    ShadowDepth = 1
                }
                : null;
        }

        private void RecognizeDialogueOptionsCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiLangInitialized || _syncingLayoutUi || Game != _overlaySession.AppliedGame ||
                !GameWindowLocator.SupportsCaptureIdentity(Game))
            {
                return;
            }

            bool enabled = RecognizeDialogueOptionsCheckBox.IsChecked == true;
            _overlaySession.SetDialogueOptionScan(enabled);
            if (!enabled)
            {
                _mainWindow?.ResetDialogueOptions();
                _mainWindow?.ForgetDialogueLearning(_overlaySession.AppliedGame);
            }
            RefreshExtraPathDisplayRows();
        }

        private void RefreshDialogueOptionAvailability()
        {
            // The selector is pending until Apply. Do not toggle or erase learning
            // for the outgoing game while the user is configuring another one.
            bool applied = Game == _overlaySession.AppliedGame;
            bool supported = GameWindowLocator.SupportsCaptureIdentity(Game);
            DialogueOptionScanPanel.IsEnabled = applied && supported;
            DialogueOptionPendingGameHint.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,
                supported ? "Config_DialogueOptionsPendingGame" : "Config_DialogueOptionsUnsupported");
            DialogueOptionPendingGameHint.Visibility = applied && supported ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshAppliedLayoutUi()
        {
            RefreshDialogueOptionAvailability();
            _syncingLayoutUi = true;
            try
            {
                if (RecognizeDarkScreenSubtitlesCheckBox != null)
                {
                    RecognizeDarkScreenSubtitlesCheckBox.IsChecked = _overlaySession.DarkScreenScanOn;
                }

                if (RecognizeDialogueOptionsCheckBox != null)
                {
                    RecognizeDialogueOptionsCheckBox.IsChecked = GameWindowLocator.SupportsCaptureIdentity(_overlaySession.AppliedGame)
                        && _overlaySession.DialogueOptionScanOn;
                }
            }
            finally
            {
                _syncingLayoutUi = false;
            }

            RefreshPairPage();
            RefreshExtraPathDisplayRows();
        }

        private void BoxDarkScreenDisplay_Click(object sender, RoutedEventArgs e)
        {
            notifyIcon.BoxDarkScreenDisplay();
            RefreshExtraPathDisplayRows();
        }

        private void BoxDialogueOptionDisplay_Click(object sender, RoutedEventArgs e)
        {
            notifyIcon.BoxDialogueOptionDisplay();
            RefreshExtraPathDisplayRows();
        }

        private void AdjustDarkScreenDisplay_Click(object sender, RoutedEventArgs e)
        {
            _overlaySession.TryToggleDarkScreenDisplayAdjust();
            RefreshPairPage();
            RefreshExtraPathDisplayRows();
        }

        private void AdjustDialogueOptionDisplay_Click(object sender, RoutedEventArgs e)
        {
            _overlaySession.TryToggleDialogueOptionDisplayAdjust();
            RefreshPairPage();
            RefreshExtraPathDisplayRows();
        }

        private void ClearDarkScreenDisplay_Click(object sender, RoutedEventArgs e)
        {
            _overlaySession.ClearDarkScreenDisplay();
            RefreshExtraPathDisplayRows();
        }

        private void ClearDialogueOptionDisplay_Click(object sender, RoutedEventArgs e)
        {
            _overlaySession.ClearDialogueOptionDisplay();
            RefreshExtraPathDisplayRows();
        }

        public void RefreshExtraPathDisplayRows()
        {
            RefreshSubtitlePreviewRegions();
            bool darkScanOn = RecognizeDarkScreenSubtitlesCheckBox != null
                && RecognizeDarkScreenSubtitlesCheckBox.IsChecked == true;
            if (DarkScreenDisplayRow != null)
            {
                DarkScreenDisplayRow.Visibility = darkScanOn ? Visibility.Visible : Visibility.Collapsed;
            }

            UpdateExtraPathAdjustButton(
                AdjustDarkScreenDisplayButton,
                _overlaySession.DarkScreenDisplay.IsValid,
                _overlaySession.ArmedTarget == OverlayAdjustTarget.DarkScreenDisplay);

            bool dialogueScanOn = RecognizeDialogueOptionsCheckBox != null
                && RecognizeDialogueOptionsCheckBox.IsChecked == true;
            if (DialogueOptionDisplayRow != null)
            {
                DialogueOptionDisplayRow.Visibility = dialogueScanOn ? Visibility.Visible : Visibility.Collapsed;
            }

            UpdateExtraPathStatus(
                DialogueOptionDisplayStatus,
                _overlaySession.DialogueOptionDisplay,
                "ExtraPath_DialogueFollowVoicePrimary");
            UpdateExtraPathAdjustButton(
                AdjustDialogueOptionDisplayButton,
                _overlaySession.DialogueOptionDisplay.IsValid,
                _overlaySession.ArmedTarget == OverlayAdjustTarget.DialogueOptionDisplay);
        }

        private void UpdateExtraPathStatus(System.Windows.Controls.TextBlock status, OverlayRect display, string unsetKey)
        {
            if (status == null)
            {
                return;
            }

            if (display == null || !display.IsValid)
            {
                status.Text = TryFindResource(unsetKey) as string ?? string.Empty;
                return;
            }

            string setLabel = TryFindResource("ExtraPath_DisplaySet") as string ?? string.Empty;
            status.Text = setLabel + " " + display.X + ", " + display.Y + ", " + display.Width + ", " + display.Height;
        }

        private static void UpdateExtraPathAdjustButton(
            System.Windows.Controls.Button button,
            bool canAdjust,
            bool armed)
        {
            if (button == null)
            {
                return;
            }

            button.IsEnabled = canAdjust || armed;
            if (armed)
            {
                button.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD4, 0xB4, 0x4A));
                button.BorderThickness = new Thickness(2);
            }
            else
            {
                button.ClearValue(System.Windows.Controls.Control.BorderBrushProperty);
                button.ClearValue(System.Windows.Controls.Control.BorderThicknessProperty);
            }
        }

        internal static string EnsureLanguagePackFolder(string root, string game)
        {
            if (string.IsNullOrWhiteSpace(game) || game.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                game.EndsWith(".") || game != game.Trim())
                throw new ArgumentException(nameof(game));

            Directory.CreateDirectory(root);
            var storage = GameDataStorage.ForRoot(root);
            storage.EnsureGame(game);
            return Path.Combine(storage.DefaultLocation, game);
        }

        private void LanguagePackFolder_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            bool ready = TryPrepareGame(Game);
            string folder = RefreshLanguagePackInfo();
            if (ready && folder != null) OpenLink(folder);
        }

        private void Hyperlink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            e.Handled = true;
            OpenLink(e.Uri.AbsoluteUri);
        }

        private void OpenLink(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowLinkError(target, ex);
            }
        }

        private void ShowLinkError(string target, Exception ex)
        {
            Logger.Log.Error(ex);
            string message = string.Format((string)FindResource("Link_OpenFailed"), target);
            System.Windows.MessageBox.Show(this, message + Environment.NewLine + ex.Message, Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void SubtitleColor_Click(object sender, RoutedEventArgs e)
        {
            var colorWindow = new SubtitleColor
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            colorWindow.ShowDialog();
            SubtitleStylePreview.Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["SubtitleForegroundBrush"];
        }

        private void Favorites_Click(object sender, RoutedEventArgs e)
        {
            FavoritesWindow.Open(_mainWindow, _supportedGames);
        }

        private void TextSearch_Click(object sender, RoutedEventArgs e)
        {
            if (_supportedGames.Count == 0) return;
            if (_textSearchWindow == null)
            {
                _textSearchWindow = new TextSearchWindow(_supportedGames)
                {
                    Owner = _mainWindow,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };
                _textSearchWindow.Closed += (closedSender, closedArgs) => _textSearchWindow = null;
                _textSearchWindow.Show();
            }
            if (_textSearchWindow.WindowState == WindowState.Minimized)
            {
                _textSearchWindow.WindowState = WindowState.Normal;
            }
            _textSearchWindow.Activate();
        }
    }
}
