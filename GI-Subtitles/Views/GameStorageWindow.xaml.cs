using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using GI_Subtitles.Core.Storage;
using Forms = System.Windows.Forms;

namespace GI_Subtitles.Views
{
    public partial class GameStorageWindow : Window
    {
        private readonly GameDataStorage _storage;
        private readonly string[] _games;
        private bool _busy;
        private string _destination;

        private GameStorageWindow(GameDataStorage storage)
        {
            _storage = storage;
            InitializeComponent();
            MaxWidth = SystemParameters.WorkArea.Width * 0.95;
            MaxHeight = SystemParameters.WorkArea.Height * 0.90;
        }

        internal GameStorageWindow(GameDataStorage storage, string[] games) : this(storage)
        {
            _games = games;
            Loaded += Inspect_Click;
        }

        private string Text(string key, params object[] args) => string.Format((string)FindResource(key), args);

        internal static string SizeLabel(long bytes)
        {
            string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
            double size = bytes;
            int unit = 0;
            while (size >= 1024 && unit < units.Length - 1)
            {
                size /= 1024;
                unit++;
            }
            return $"{size:0.##} {units[unit]}";
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            SettingsPanel.IsEnabled = !busy;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_busy) e.Cancel = true;
        }

        private void ShowStatus(string message, bool error = false)
        {
            Status.Text = message;
            Status.Foreground = error ? Brushes.Firebrick : Brushes.DimGray;
            Status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void Inspect_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            Preview.Visibility = Confirm.Visibility = Visibility.Collapsed;
            await InspectAsync(null, preview: false);
        }

        private async void Restore_Click(object sender, RoutedEventArgs e) =>
            await InspectAsync(null, preview: true);

        private async void Choose_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            try
            {
                string folder = PickFolder(this, Text("Storage_PickFolder"));
                if (folder == null) return;
                string destination = string.Equals(new DirectoryInfo(folder).Name, "GI-Subtitles",
                    StringComparison.OrdinalIgnoreCase) ? folder : Path.Combine(folder, "GI-Subtitles");
                if (string.Equals(destination, _storage.Location, StringComparison.OrdinalIgnoreCase))
                {
                    ShowStatus(Text("Storage_SameLocation"));
                    return;
                }
                await InspectAsync(destination, preview: true);
            }
            catch (Exception ex) { ShowStatus(ex.Message, error: true); }
        }

        private async Task InspectAsync(string destination, bool preview)
        {
            if (_busy) return;
            SetBusy(true);
            ShowStatus(Text("Storage_Checking"));
            try
            {
                CurrentPath.Text = _storage.Location;
                if (!preview) destination = CurrentPath.Text;
                StorageReport report = await Task.Run(() => _storage.Inspect(_games, destination));
                Usage.Text = Text("Storage_Usage", report.GameCount, SizeLabel(report.Bytes));
                string free = Text("Storage_Free", SizeLabel(report.AvailableBytes));
                if (preview)
                {
                    _destination = destination;
                    TargetPath.Text = report.Location;
                    TargetFree.Text = free;
                    Preview.Visibility = Confirm.Visibility = Visibility.Visible;
                    Choose.Visibility = Restore.Visibility = Visibility.Collapsed;
                }
                else
                {
                    CurrentFree.Text = free;
                    Retry.Visibility = Visibility.Collapsed;
                    Choose.Visibility = Visibility.Visible;
                    Restore.Visibility = _storage.IsDefault ? Visibility.Collapsed : Visibility.Visible;
                }
                ShowStatus(null);
            }
            catch (Exception ex)
            {
                if (!preview)
                {
                    Retry.Visibility = Visibility.Visible;
                    Choose.Visibility = Restore.Visibility = Visibility.Collapsed;
                }
                ShowStatus(ex.Message, error: true);
            }
            finally { SetBusy(false); }
        }

        private async void Confirm_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !Preview.IsVisible) return;
            SetBusy(true);
            ShowStatus(Text("Storage_Checking"));
            try { await Task.Run(() => _storage.Schedule(_games, _destination)); }
            catch (Exception ex)
            {
                ShowStatus(ex.Message, error: true);
                return;
            }
            finally { SetBusy(false); }
            DialogResult = true;
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!Directory.Exists(_storage.Location))
                    throw new DirectoryNotFoundException(Text("Storage_UnavailableFolder", _storage.Location));
                Process.Start(new ProcessStartInfo(_storage.Location) { UseShellExecute = true });
            }
            catch (Exception ex) { ShowStatus(ex.Message, error: true); }
        }

        private sealed class FolderPickerOwner : Forms.IWin32Window
        {
            public FolderPickerOwner(Window window) { Handle = new WindowInteropHelper(window).Handle; }
            public IntPtr Handle { get; }
        }

        internal static string PickFolder(Window owner, string description)
        {
            using var dialog = new Forms.FolderBrowserDialog { Description = description };
            var result = owner == null ? dialog.ShowDialog() : dialog.ShowDialog(new FolderPickerOwner(owner));
            return result == Forms.DialogResult.OK ? dialog.SelectedPath : null;
        }

        // The copy worker reports every block. Throttle before Progress<T>
        // posts to the dispatcher, but show the switch to verification at once.
        private sealed class MigrationProgress : Progress<StorageProgress>
        {
            private readonly Stopwatch _interval = new Stopwatch();
            private bool _copyComplete;

            public MigrationProgress(GameStorageWindow dialog) : base(dialog.ReportProgress) { }

            protected override void OnReport(StorageProgress update)
            {
                bool complete = update.CompletedBytes >= update.TotalBytes;
                if (_interval.IsRunning && _interval.ElapsedMilliseconds < 100 && _copyComplete == complete) return;
                _copyComplete = complete;
                _interval.Restart();
                base.OnReport(update);
            }
        }

        // Run before the main window opens so no game data files are in use.
        internal static void RunMigration(GameDataStorage storage, Action<GameStorageWindow> configure = null)
        {
            var previousMainWindow = Application.Current.MainWindow;
            var dialog = new GameStorageWindow(storage)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ShowInTaskbar = true
            };
            dialog.SettingsPanel.Visibility = Visibility.Collapsed;
            dialog.MigrationPanel.Visibility = Visibility.Visible;
            dialog.SetBusy(true);
            ExceptionDispatchInfo failure = null;
            async void ResumeOnLoad(object sender, RoutedEventArgs args)
            {
                dialog.Loaded -= ResumeOnLoad;
                try
                {
                    var progress = new MigrationProgress(dialog);
                    await Task.Run(() => storage.Resume(progress));
                }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
                finally
                {
                    dialog.SetBusy(false);
                    dialog.Close();
                }
            }
            dialog.Loaded += ResumeOnLoad;
            try
            {
                configure?.Invoke(dialog);
                dialog.ShowDialog();
            }
            finally { Application.Current.MainWindow = previousMainWindow; }
            failure?.Throw();
        }

        private void ReportProgress(StorageProgress update)
        {
            // Copying all bytes can still leave verification and link changes.
            Transfer.IsIndeterminate = update.CompletedBytes >= update.TotalBytes;
            if (update.TotalBytes > 0)
                Transfer.Value = 100.0 * update.CompletedBytes / update.TotalBytes;
            ProgressDetail.Text = $"{update.Game}    {SizeLabel(update.CompletedBytes)} / {SizeLabel(update.TotalBytes)}";
        }
    }
}
