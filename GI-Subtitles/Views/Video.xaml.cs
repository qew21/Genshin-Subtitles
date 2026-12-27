using OpenCvSharp;
using PaddleOCRSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Newtonsoft.Json;
using GI_Subtitles.Models;
using GI_Subtitles.Services.Video;
using GI_Subtitles.Services.Translation;
using GI_Subtitles.Core.Config;
using GI_Subtitles.Common;
using static GI_Subtitles.Core.Config.Config;

namespace GI_Subtitles.Views
{
    /// <summary>
    /// Video.xaml interaction logic
    /// </summary>
    public partial class Video : System.Windows.Window
    {
        private string _videoPath = null;
        private System.Drawing.Size _videoResolution;
        private System.Windows.Point _startPoint;
        private bool _isSelecting = false;
        private bool _isMoving = false;
        private bool _isResizing = false;
        private ResizeHandle _resizeHandle = ResizeHandle.None;
        private System.Windows.Point _lastMousePos;
        private System.Windows.Rect _imageBounds; // The actual display area of the image in the Canvas
        private double _currentTimeSeconds = 0; // The current display time point (seconds)
        private double _totalDurationSeconds = 0; // The total duration of the video (seconds)
        private double _videoFps = 0; // The frame rate of the video
        private bool _isSliderDragging = false; // Whether the slider is being dragged
        private bool _keepSelectionVisible = false; // Whether to keep the selection visible
        private bool _isEditingSubtitle = false; // Whether to mark whether the subtitle is being edited
        private VideoCapture videoCapture;
        private CancellationTokenSource _processing;
        private OptimizedMatcher _matcher;
        PaddleOCREngine engine;

        // Store the user-selected region (GDI Rectangle)
        public System.Drawing.Rectangle SelectedRegion { get; private set; }

        // Subtitle list
        public ObservableCollection<SubtitleItem> Subtitles { get; set; } = new ObservableCollection<SubtitleItem>();

        // The current list of subtitles being processed (for export)
        private List<SrtEntry> _currentSrtEntries = new List<SrtEntry>();

        private enum ResizeHandle
        {
            None,
            TopLeft,
            TopRight,
            BottomLeft,
            BottomRight,
            Top,
            Bottom,
            Left,
            Right
        }

        public Video(PaddleOCREngine _engine, OptimizedMatcher matcher = null)
        {
            engine = _engine;
            _matcher = matcher;
            InitializeComponent();

            // Bring the newly opened window to the front once, then return it to normal
            // z-order so users can minimize it or switch to other applications naturally.
            Topmost = true;
            Loaded += (s, e) =>
            {
                Activate();
                Dispatcher.BeginInvoke(new Action(() => Topmost = false),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };
            Closing += (s, e) =>
            {
                if (_processing == null) return;
                // The settings window owns the OCR engine. Do not return it to
                // the owner until the current native OCR call has finished.
                e.Cancel = true;
                _processing.Cancel();
                ProgressStatusText.Text = "正在停止处理…";
            };
            Closed += (s, e) =>
            {
                videoCapture?.Dispose();
                videoCapture = null;
            };

            // A cancelled drag must not leave a stale confirmed region enabled.
            SelectionCanvas.LostMouseCapture += (s, e) =>
            {
                if (!_isSelecting && !_isMoving && !_isResizing) return;
                _isSelecting = _isMoving = _isResizing = false;
                _resizeHandle = ResizeHandle.None;
                ClearSelection();
            };
            PreviewImage.Loaded += (s, e) => UpdateImageBounds();
            PreviewImage.SizeChanged += (s, e) => UpdateImageBounds();

            PreviewContainer.SizeChanged += (s, e) => UpdateImageBounds();

            // Bind the subtitle list
            SubtitleListBox.ItemsSource = Subtitles;

            // Initialize the progress panel
            ProgressPanel.Visibility = Visibility.Collapsed;
            // Initialize the status text (always visible)
            ProgressStatusText.Text = "";
            ProgressSpeedText.Text = "";
        }

        private void UpdateImageBounds()
        {
            if (PreviewImage.Source == null) return;

            var source = PreviewImage.Source as BitmapSource;
            if (source == null) return;

            var container = PreviewContainer;
            if (container.ActualWidth <= 0 || container.ActualHeight <= 0) return;

            // Calculate the actual display area of the image in the container (considering Stretch="Uniform")
            var pending = SelectionRect.Visibility == Visibility.Visible && SelectedRegion.IsEmpty &&
                !_isSelecting && !_isMoving && !_isResizing && _imageBounds.Width > 0 && _imageBounds.Height > 0
                ? GetSelectedRegionInVideoSpace() : System.Drawing.Rectangle.Empty;
            double scale = Math.Min(
                container.ActualWidth / source.PixelWidth,
                container.ActualHeight / source.PixelHeight);

            double renderedWidth = source.PixelWidth * scale;
            double renderedHeight = source.PixelHeight * scale;

            // The canvas covers the entire grid, so the offset is relative to the grid
            // The image is centered in the grid
            double offsetX = (container.ActualWidth - renderedWidth) / 2;
            double offsetY = (container.ActualHeight - renderedHeight) / 2;

            _imageBounds = new System.Windows.Rect(
                offsetX,
                offsetY,
                renderedWidth,
                renderedHeight);

            if (SelectionRect.Visibility == Visibility.Visible && !SelectedRegion.IsEmpty)
                ShowRegion(SelectedRegion);
            else if (!pending.IsEmpty) ShowRegion(pending);
        }

        private void OpenVideo_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Video files|*.mp4;*.avi;*.mov;*.mkv|All files|*.*"
            };

            if (dialog.ShowDialog() == true) TryOpenVideo(dialog.FileName);
        }

        private void TryOpenVideo(string path)
        {
            try { OpenVideo(path); }
            catch (Exception ex)
            {
                Logger.Log.Error(ex);
                MessageBox.Show($"无法打开视频 {path}：{ex.Message}", "视频", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // The picker and file drop must switch path, decoder and preview together.
        // Leave the existing video intact when the replacement cannot be decoded.
        internal void OpenVideo(string path)
        {
            var next = new VideoCapture(path);
            try
            {
                if (!next.IsOpened()) throw new InvalidDataException("无法打开视频文件。");
                double fps = next.Fps;
                int count = next.FrameCount;
                if (!(fps > 0) || double.IsInfinity(fps) || count <= 0)
                    throw new InvalidDataException("无法读取视频帧率或时长。");
                using var first = new Mat();
                if (!next.Read(first) || first.Empty()) throw new InvalidDataException("无法解码视频首帧。");
                var preview = MatToBitmapSource(first);
                videoCapture?.Dispose();
                videoCapture = next;
                next = null;
                _videoPath = path;
                _videoResolution = new System.Drawing.Size(first.Width, first.Height);
                _videoFps = fps;
                _totalDurationSeconds = count / fps;
                _isSliderDragging = false;
                _isSelecting = _isMoving = _isResizing = false;
                _resizeHandle = ResizeHandle.None;
                ClearSelection();
                Subtitles.Clear();
                _currentSrtEntries.Clear();
                ManualInputTextBox.Clear();
                ManualOutputTextBox.Clear();
                ManualOutputTextBox.ToolTip = null;
                ManualMatchResultTextBox.Clear();
                ExportSrtButton.Visibility = ProgressPanel.Visibility = Visibility.Collapsed;
                ProgressStatusText.Text = ProgressSpeedText.Text = "";
                ProgressStatusText.ToolTip = null;
                TimeSlider.Maximum = 1000;
                TimeSlider.IsEnabled = JumpToTime.IsEnabled = LoadRegion.IsEnabled = true;
                ShowPreviewFrame(preview, 0);
                PreviewImage.UpdateLayout();
                UpdateImageBounds();
                TryAutoLoadRegion();
            }
            finally { next?.Dispose(); }
        }

        private void ShowPreviewFrame(BitmapSource source, double time)
        {
            PreviewImage.Source = source;
            SelectionCanvas.Visibility = Visibility.Visible;
            _currentTimeSeconds = time;
            TimeInput.Text = FormatTimeString(time);
            UpdateTimeSliderPosition();
            UpdateTimeDisplay();
            if (!_keepSelectionVisible) HideSelection();
        }

        internal void SeekPreview(double timeSeconds)
        {
            if (videoCapture == null || double.IsNaN(timeSeconds) || double.IsInfinity(timeSeconds))
                throw new InvalidOperationException("视频或跳转时间无效。");
            using var mat = new Mat();
            double actual = SeekFrame(videoCapture, timeSeconds, mat);
            ShowPreviewFrame(MatToBitmapSource(mat), actual);
        }

        internal static double SeekFrame(VideoCapture capture, double target, Mat frame)
        {
            // OpenCV also converts PosMsec seeks to frame numbers using average
            // FPS. Verify the returned presentation time before showing a frame.
            double fps = capture.Fps;
            int count = capture.FrameCount;
            target = Math.Max(0, Math.Min(target, count / fps));
            int lower = 0, upper = count - 1;
            int index = Math.Min(upper, (int)Math.Floor(target * fps + 1e-7));
            double bestTime = -1;
            using var probe = new Mat();
            while (lower <= upper)
            {
                if (!capture.Set(VideoCaptureProperties.PosFrames, index) || !capture.Read(probe) || probe.Empty())
                    throw new InvalidDataException($"无法读取第 {index + 1} 帧。");
                double pts = VideoProcessor.FrameSeconds(capture);
                if (!(pts >= 0) || double.IsInfinity(pts) || (index > 0 && pts == 0))
                {
                    Logger.Log.Warn($"预览帧 {index + 1} 的时间戳不可用，按 {fps:F3} FPS 估算。");
                    pts = index / fps;
                }
                if (pts <= target + 1e-7 || index == 0)
                {
                    if (pts > bestTime)
                    {
                        probe.CopyTo(frame);
                        bestTime = pts;
                    }
                    if (target - pts < 1 / fps) break;
                    // On VFR sources the last advertised frame number can still
                    // land before the final group of pictures. Decode its tail.
                    if (index == count - 1)
                    {
                        while (capture.Grab())
                        {
                            double next = VideoProcessor.FrameSeconds(capture);
                            if (!(next > bestTime) || next > target + 1e-7) break;
                            if (!capture.Retrieve(frame) || frame.Empty())
                                throw new InvalidDataException("无法解码视频末尾帧。");
                            bestTime = next;
                        }
                        break;
                    }
                    lower = index + 1;
                }
                else upper = index - 1;
                index = lower + (upper - lower) / 2;
            }
            if (bestTime < 0) throw new InvalidDataException("无法定位视频帧。");
            return bestTime;
        }

        private void LoadFrameAtTime(double timeSeconds)
        {
            try { SeekPreview(timeSeconds); }
            catch (Exception ex)
            {
                _isSliderDragging = false;
                UpdateTimeSliderPosition();
                MessageBox.Show($"视频定位失败：{ex.Message}", "视频", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateCurrentTimeDisplay()
        {
            var timeSpan = TimeSpan.FromSeconds(_currentTimeSeconds);
            if (timeSpan.TotalHours >= 1)
            {
                CurrentTimeText.Text = $"{(long)timeSpan.TotalHours:D2}:{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";
            }
            else
            {
                CurrentTimeText.Text = $"{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";
            }

            // Update the time axis information display (if initialized)
            if (ManualMatchTimeInfo != null && !string.IsNullOrEmpty(_videoPath))
            {
                double defaultEndTime = _currentTimeSeconds + 3.0;
                if (_totalDurationSeconds > 0 && defaultEndTime > _totalDurationSeconds)
                {
                    defaultEndTime = _totalDurationSeconds;
                }
                ManualMatchTimeInfo.Text = $"Time axis: {FormatTimeString(_currentTimeSeconds)} --> {FormatTimeString(defaultEndTime)} (default 3s)";
            }
        }

        private void UpdateTimeDisplay()
        {
            UpdateCurrentTimeDisplay();

            // Update the total duration display
            if (_totalDurationSeconds > 0)
            {
                var totalSpan = TimeSpan.FromSeconds(_totalDurationSeconds);
                if (totalSpan.TotalHours >= 1)
                {
                    TotalTimeText.Text = $"{(long)totalSpan.TotalHours:D2}:{totalSpan.Minutes:D2}:{totalSpan.Seconds:D2}";
                }
                else
                {
                    TotalTimeText.Text = $"{totalSpan.Minutes:D2}:{totalSpan.Seconds:D2}";
                }
            }
        }

        private void UpdateTimeSliderPosition()
        {
            if (_totalDurationSeconds > 0 && !_isSliderDragging)
            {
                double ratio = _currentTimeSeconds / _totalDurationSeconds;
                TimeSlider.Value = ratio * 1000;
            }
        }

        private double ParseTimeString(string timeStr)
        {
            if (string.IsNullOrWhiteSpace(timeStr))
                throw new FormatException("请输入跳转时间。");

            // Supported formats: MM:SS or HH:MM:SS
            var parts = timeStr.Split(':');
            if (parts.Length == 2)
            {
                // MM:SS
                if (int.TryParse(parts[0], out int minutes) && minutes >= 0 &&
                    int.TryParse(parts[1], out int seconds) && seconds >= 0 && seconds < 60)
                {
                    return minutes * 60d + seconds;
                }
            }
            else if (parts.Length == 3)
            {
                // HH:MM:SS
                if (int.TryParse(parts[0], out int hours) && hours >= 0 &&
                    int.TryParse(parts[1], out int minutes) && minutes >= 0 && minutes < 60 &&
                    int.TryParse(parts[2], out int seconds) && seconds >= 0 && seconds < 60)
                {
                    return hours * 3600d + minutes * 60 + seconds;
                }
            }

            throw new FormatException("Invalid time format, please use MM:SS or HH:MM:SS format");
        }

        private string FormatTimeString(double seconds)
        {
            var timeSpan = TimeSpan.FromSeconds(seconds);
            if (timeSpan.TotalHours >= 1)
            {
                return $"{(long)timeSpan.TotalHours:D2}:{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";
            }
            else
            {
                return $"{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";
            }
        }

        private void JumpToTime_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_videoPath))
            {
                MessageBox.Show("Please open the video file first", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            try
            {
                double timeSeconds = ParseTimeString(TimeInput.Text);
                LoadFrameAtTime(timeSeconds);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to jump: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void TimeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSliderDragging && _totalDurationSeconds > 0 && !string.IsNullOrEmpty(_videoPath))
            {
                double ratio = TimeSlider.Value / 1000.0;
                double targetTime = ratio * _totalDurationSeconds;
                LoadFrameAtTime(targetTime);
            }
        }

        private void TimeSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isSliderDragging = true;
        }

        private void TimeSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isSliderDragging && _totalDurationSeconds > 0 && !string.IsNullOrEmpty(_videoPath))
            {
                double ratio = TimeSlider.Value / 1000.0;
                double targetTime = ratio * _totalDurationSeconds;
                LoadFrameAtTime(targetTime);
            }
            _isSliderDragging = false;
            UpdateTimeSliderPosition();
        }

        // Drag support
        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0)
                {
                    string filePath = files[0];
                    // Check if it is a video file
                    string ext = System.IO.Path.GetExtension(filePath).ToLower();
                    if (ext == ".mp4" || ext == ".avi" || ext == ".mov" || ext == ".mkv")
                    {
                        TryOpenVideo(filePath);
                    }
                }
            }
        }

        private void SelectionCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var pos = e.GetPosition(SelectionCanvas);

            _resizeHandle = GetResizeHandle(pos);
            if (!_imageBounds.Contains(pos) && _resizeHandle == ResizeHandle.None) return;
            if (!SelectionCanvas.CaptureMouse()) return;
            SelectedRegion = System.Drawing.Rectangle.Empty;
            ProcessVideo.IsEnabled = Confirm.IsEnabled = false;

            if (_resizeHandle != ResizeHandle.None)
            {
                _isResizing = true;
                _lastMousePos = pos;
                e.Handled = true;
                return;
            }

            // Check if it is clicked on the selection area
            if (SelectionRect.Visibility == Visibility.Visible)
            {
                var rect = new System.Windows.Rect(
                    Canvas.GetLeft(SelectionRect),
                    Canvas.GetTop(SelectionRect),
                    SelectionRect.Width,
                    SelectionRect.Height);

                if (rect.Contains(pos))
                {
                    _isMoving = true;
                    _startPoint = pos;
                    _lastMousePos = pos;
                    e.Handled = true;
                    return;
                }
            }

            // Start creating a new selection area
            if (_imageBounds.Contains(pos))
            {
                _isSelecting = true;
                _startPoint = pos;
                SelectionRect.Visibility = Visibility.Visible;
                Canvas.SetLeft(SelectionRect, pos.X);
                Canvas.SetTop(SelectionRect, pos.Y);
                SelectionRect.Width = 0;
                SelectionRect.Height = 0;
                UpdateHandles();
            }
        }

        private void SelectionCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            var current = e.GetPosition(SelectionCanvas);

            // Update the coordinate information display
            UpdateInfoDisplay(current);

            if (_isResizing)
            {
                ResizeSelection(current);
            }
            else if (_isMoving)
            {
                MoveSelection(current);
            }
            else if (_isSelecting)
            {
                CreateSelection(current);
            }
            else if (SelectionRect.Visibility == Visibility.Visible)
            {
                // Update the mouse cursor
                var handle = GetResizeHandle(current);
                UpdateCursor(handle);
            }
        }

        private void SelectionCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isSelecting || _isMoving || _isResizing)
            {
                _isSelecting = false;
                _isMoving = false;
                _isResizing = false;
                _resizeHandle = ResizeHandle.None;

                SelectionCanvas.ReleaseMouseCapture();
                // Verify that the selection is valid
                if (SelectionRect.Width < 5 || SelectionRect.Height < 5)
                {
                    ClearSelection();
                }
                else
                {
                    // Ensure that the selection is within the image boundaries
                    ConstrainSelectionToImage();
                    UpdateHandles();
                    Confirm.IsEnabled = true;
                    Clear.IsEnabled = true;
                }
            }
        }

        private void CreateSelection(System.Windows.Point current)
        {
            // Limit the selection to the image boundaries - allow reaching the boundaries (using <= instead of <)
            current.X = Math.Max(_imageBounds.Left, Math.Min(_imageBounds.Right, current.X));
            current.Y = Math.Max(_imageBounds.Top, Math.Min(_imageBounds.Bottom, current.Y));

            double x = Math.Min(_startPoint.X, current.X);
            double y = Math.Min(_startPoint.Y, current.Y);
            double width = Math.Abs(current.X - _startPoint.X);
            double height = Math.Abs(current.Y - _startPoint.Y);

            // Ensure that the selection does not exceed the image boundaries - allow reaching the boundaries
            // Use <= to ensure that the right boundary can be reached
            if (x + width > _imageBounds.Right)
            {
                width = _imageBounds.Right - x;
            }
            if (y + height > _imageBounds.Bottom)
            {
                height = _imageBounds.Bottom - y;
            }

            // Ensure the minimum size
            if (width < 10) width = 10;
            if (height < 10) height = 10;

            // Ensure that the selection does not exceed the left boundary
            if (x < _imageBounds.Left)
            {
                width = width - (_imageBounds.Left - x);
                x = _imageBounds.Left;
                if (width < 10) width = 10;
            }
            if (y < _imageBounds.Top)
            {
                height = height - (_imageBounds.Top - y);
                y = _imageBounds.Top;
                if (height < 10) height = 10;
            }

            Canvas.SetLeft(SelectionRect, x);
            Canvas.SetTop(SelectionRect, y);
            SelectionRect.Width = width;
            SelectionRect.Height = height;

            UpdateHandles();
        }

        private void MoveSelection(System.Windows.Point current)
        {
            var deltaX = current.X - _lastMousePos.X;
            var deltaY = current.Y - _lastMousePos.Y;

            double newLeft = Canvas.GetLeft(SelectionRect) + deltaX;
            double newTop = Canvas.GetTop(SelectionRect) + deltaY;

            // Limit the selection to the image boundaries - fix the right boundary problem
            newLeft = Math.Max(_imageBounds.Left, Math.Min(newLeft, _imageBounds.Right - SelectionRect.Width));
            newTop = Math.Max(_imageBounds.Top, Math.Min(newTop, _imageBounds.Bottom - SelectionRect.Height));

            Canvas.SetLeft(SelectionRect, newLeft);
            Canvas.SetTop(SelectionRect, newTop);

            _lastMousePos = current;
            UpdateHandles();
        }

        private void ResizeSelection(System.Windows.Point current)
        {
            // Limit the selection to the image boundaries
            current.X = Math.Max(_imageBounds.Left, Math.Min(_imageBounds.Right, current.X));
            current.Y = Math.Max(_imageBounds.Top, Math.Min(_imageBounds.Bottom, current.Y));

            double left = Canvas.GetLeft(SelectionRect);
            double top = Canvas.GetTop(SelectionRect);
            double width = SelectionRect.Width;
            double height = SelectionRect.Height;
            double right = left + width;
            double bottom = top + height;

            switch (_resizeHandle)
            {
                case ResizeHandle.TopLeft:
                    left = current.X;
                    top = current.Y;
                    break;
                case ResizeHandle.TopRight:
                    right = current.X;
                    top = current.Y;
                    break;
                case ResizeHandle.BottomLeft:
                    left = current.X;
                    bottom = current.Y;
                    break;
                case ResizeHandle.BottomRight:
                    right = current.X;
                    bottom = current.Y;
                    break;
                case ResizeHandle.Top:
                    top = current.Y;
                    break;
                case ResizeHandle.Bottom:
                    bottom = current.Y;
                    break;
                case ResizeHandle.Left:
                    left = current.X;
                    break;
                case ResizeHandle.Right:
                    right = current.X;
                    break;
            }

            // Ensure the minimum size
            if (right - left < 10) right = left + 10;
            if (bottom - top < 10) bottom = top + 10;

            // Limit the selection to the image boundaries - allow reaching the boundaries
            // First limit right and bottom, allow them to equal the boundaries
            right = Math.Min(right, _imageBounds.Right);
            bottom = Math.Min(bottom, _imageBounds.Bottom);

            // Then limit left and top, ensure that the selection does not exceed the left and upper boundaries
            left = Math.Max(_imageBounds.Left, left);
            top = Math.Max(_imageBounds.Top, top);

            // If the adjustment causes the size to be too small, adjust the other side
            if (right - left < 10)
            {
                if (_resizeHandle == ResizeHandle.Left || _resizeHandle == ResizeHandle.TopLeft || _resizeHandle == ResizeHandle.BottomLeft)
                    left = right - 10;
                else
                    right = left + 10;
            }
            if (bottom - top < 10)
            {
                if (_resizeHandle == ResizeHandle.Top || _resizeHandle == ResizeHandle.TopLeft || _resizeHandle == ResizeHandle.TopRight)
                    top = bottom - 10;
                else
                    bottom = top + 10;
            }

            // Finally ensure that the selection does not exceed the boundaries
            left = Math.Max(_imageBounds.Left, Math.Min(left, _imageBounds.Right - 10));
            top = Math.Max(_imageBounds.Top, Math.Min(top, _imageBounds.Bottom - 10));
            right = Math.Max(left + 10, Math.Min(right, _imageBounds.Right));
            bottom = Math.Max(top + 10, Math.Min(bottom, _imageBounds.Bottom));

            Canvas.SetLeft(SelectionRect, left);
            Canvas.SetTop(SelectionRect, top);
            SelectionRect.Width = right - left;
            SelectionRect.Height = bottom - top;

            _lastMousePos = current;
            UpdateHandles();
        }

        private ResizeHandle GetResizeHandle(System.Windows.Point pos)
        {
            if (SelectionRect.Visibility != Visibility.Visible) return ResizeHandle.None;

            double left = Canvas.GetLeft(SelectionRect);
            double top = Canvas.GetTop(SelectionRect);
            double right = left + SelectionRect.Width;
            double bottom = top + SelectionRect.Height;

            const double handleSize = 12; // Handle detection area

            // Check each handle
            if (Math.Abs(pos.X - left) < handleSize && Math.Abs(pos.Y - top) < handleSize)
                return ResizeHandle.TopLeft;
            if (Math.Abs(pos.X - right) < handleSize && Math.Abs(pos.Y - top) < handleSize)
                return ResizeHandle.TopRight;
            if (Math.Abs(pos.X - left) < handleSize && Math.Abs(pos.Y - bottom) < handleSize)
                return ResizeHandle.BottomLeft;
            if (Math.Abs(pos.X - right) < handleSize && Math.Abs(pos.Y - bottom) < handleSize)
                return ResizeHandle.BottomRight;
            if (Math.Abs(pos.Y - top) < handleSize && pos.X >= left && pos.X <= right)
                return ResizeHandle.Top;
            if (Math.Abs(pos.Y - bottom) < handleSize && pos.X >= left && pos.X <= right)
                return ResizeHandle.Bottom;
            if (Math.Abs(pos.X - left) < handleSize && pos.Y >= top && pos.Y <= bottom)
                return ResizeHandle.Left;
            if (Math.Abs(pos.X - right) < handleSize && pos.Y >= top && pos.Y <= bottom)
                return ResizeHandle.Right;

            return ResizeHandle.None;
        }

        private void UpdateCursor(ResizeHandle handle)
        {
            switch (handle)
            {
                case ResizeHandle.TopLeft:
                case ResizeHandle.BottomRight:
                    SelectionCanvas.Cursor = Cursors.SizeNWSE;
                    break;
                case ResizeHandle.TopRight:
                case ResizeHandle.BottomLeft:
                    SelectionCanvas.Cursor = Cursors.SizeNESW;
                    break;
                case ResizeHandle.Top:
                case ResizeHandle.Bottom:
                    SelectionCanvas.Cursor = Cursors.SizeNS;
                    break;
                case ResizeHandle.Left:
                case ResizeHandle.Right:
                    SelectionCanvas.Cursor = Cursors.SizeWE;
                    break;
                default:
                    SelectionCanvas.Cursor = Cursors.Arrow;
                    break;
            }
        }

        private void UpdateHandles()
        {
            if (SelectionRect.Visibility != Visibility.Visible)
            {
                HandleTopLeft.Visibility = Visibility.Collapsed;
                HandleTopRight.Visibility = Visibility.Collapsed;
                HandleBottomLeft.Visibility = Visibility.Collapsed;
                HandleBottomRight.Visibility = Visibility.Collapsed;
                HandleTop.Visibility = Visibility.Collapsed;
                HandleBottom.Visibility = Visibility.Collapsed;
                HandleLeft.Visibility = Visibility.Collapsed;
                HandleRight.Visibility = Visibility.Collapsed;
                return;
            }

            double left = Canvas.GetLeft(SelectionRect);
            double top = Canvas.GetTop(SelectionRect);
            double right = left + SelectionRect.Width;
            double bottom = top + SelectionRect.Height;
            double centerX = left + SelectionRect.Width / 2;
            double centerY = top + SelectionRect.Height / 2;

            Canvas.SetLeft(HandleTopLeft, left - 4);
            Canvas.SetTop(HandleTopLeft, top - 4);
            Canvas.SetLeft(HandleTopRight, right - 4);
            Canvas.SetTop(HandleTopRight, top - 4);
            Canvas.SetLeft(HandleBottomLeft, left - 4);
            Canvas.SetTop(HandleBottomLeft, bottom - 4);
            Canvas.SetLeft(HandleBottomRight, right - 4);
            Canvas.SetTop(HandleBottomRight, bottom - 4);
            Canvas.SetLeft(HandleTop, centerX - 4);
            Canvas.SetTop(HandleTop, top - 4);
            Canvas.SetLeft(HandleBottom, centerX - 4);
            Canvas.SetTop(HandleBottom, bottom - 4);
            Canvas.SetLeft(HandleLeft, left - 4);
            Canvas.SetTop(HandleLeft, centerY - 4);
            Canvas.SetLeft(HandleRight, right - 4);
            Canvas.SetTop(HandleRight, centerY - 4);

            HandleTopLeft.Visibility = Visibility.Visible;
            HandleTopRight.Visibility = Visibility.Visible;
            HandleBottomLeft.Visibility = Visibility.Visible;
            HandleBottomRight.Visibility = Visibility.Visible;
            HandleTop.Visibility = Visibility.Visible;
            HandleBottom.Visibility = Visibility.Visible;
            HandleLeft.Visibility = Visibility.Visible;
            HandleRight.Visibility = Visibility.Visible;
        }

        private void ConstrainSelectionToImage()
        {
            double left = Canvas.GetLeft(SelectionRect);
            double top = Canvas.GetTop(SelectionRect);
            double width = SelectionRect.Width;
            double height = SelectionRect.Height;

            // Ensure that the selection is within the image boundaries - allow reaching the boundaries
            left = Math.Max(_imageBounds.Left, Math.Min(left, _imageBounds.Right - width));
            top = Math.Max(_imageBounds.Top, Math.Min(top, _imageBounds.Bottom - height));
            // Allow width to reach the right boundary
            width = Math.Min(width, _imageBounds.Right - left);
            height = Math.Min(height, _imageBounds.Bottom - top);

            // Ensure the minimum size
            if (width < 10) width = 10;
            if (height < 10) height = 10;

            Canvas.SetLeft(SelectionRect, left);
            Canvas.SetTop(SelectionRect, top);
            SelectionRect.Width = width;
            SelectionRect.Height = height;
        }

        private void UpdateInfoDisplay(System.Windows.Point mousePos)
        {
            if (SelectionRect.Visibility == Visibility.Visible)
            {
                var rect = GetSelectedRegionInVideoSpace();
                InfoText.Text = $"Selection: X={rect.X}, Y={rect.Y}, W={rect.Width}, H={rect.Height}\n" +
                               $"Video: {_videoResolution.Width}x{_videoResolution.Height}";
                InfoBorder.Visibility = Visibility.Visible;

                // Place the information box above the selection
                double left = Canvas.GetLeft(SelectionRect);
                double top = Canvas.GetTop(SelectionRect);
                Canvas.SetLeft(InfoBorder, left);
                Canvas.SetTop(InfoBorder, Math.Max(0, top - 50));
            }
            else
            {
                InfoBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void ClearSelection_Click(object sender, RoutedEventArgs e)
        {
            ClearSelection();
        }

        private void ClearSelection()
        {
            SelectedRegion = System.Drawing.Rectangle.Empty;
            ProcessVideo.IsEnabled = false;
            _keepSelectionVisible = false;
            ToggleSelectionButton.Content = "显示选区";
            HideSelection();
        }

        private void HideSelection()
        {
            SelectionRect.Visibility = Visibility.Collapsed;
            UpdateHandles();
            InfoBorder.Visibility = Visibility.Collapsed;
            Confirm.IsEnabled = false;
            Clear.IsEnabled = !SelectedRegion.IsEmpty;
        }

        private void ConfirmRegion_Click(object sender, RoutedEventArgs e)
        {
            // Convert the WPF coordinates to the original video resolution coordinates
            var rect = GetSelectedRegionInVideoSpace();
            if (rect.IsEmpty) return;
            SelectedRegion = rect;
            ProcessVideo.IsEnabled = true;

            // Save the selection information to the JSON file
            try
            {
                SaveRegionToJson(rect);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"选区已在本次会话中生效，保存失败：{ex.Message}", "视频", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            MessageBox.Show($"Selected region: {rect.X}, {rect.Y}, {rect.Width}x{rect.Height}\n" +
                            $"Video resolution: {_videoResolution.Width}x{_videoResolution.Height}\n" +
                            $"Time: {FormatTimeString(_currentTimeSeconds)}\n" +
                            $"Selection information saved to JSON file",
                            "Region confirmed", MessageBoxButton.OK, MessageBoxImage.Information);

        }

        private string GetJsonFilePath()
        {
            if (string.IsNullOrEmpty(_videoPath))
                return System.IO.Path.Combine(Environment.CurrentDirectory, "region_info.json");

            // Use the directory of the video file
            string videoDir = System.IO.Path.GetDirectoryName(_videoPath);
            string videoName = System.IO.Path.GetFileNameWithoutExtension(_videoPath);
            return System.IO.Path.Combine(videoDir, $"{videoName}_region.json");
        }

        private void SaveRegionToJson(System.Drawing.Rectangle rect)
        {
            var regionInfo = new RegionInfo
            {
                VideoPath = _videoPath,
                TimeCode = FormatTimeString(_currentTimeSeconds),
                X = rect.X,
                Y = rect.Y,
                Width = rect.Width,
                Height = rect.Height,
                VideoWidth = _videoResolution.Width,
                VideoHeight = _videoResolution.Height
            };

            string jsonPath = GetJsonFilePath();
            string json = JsonConvert.SerializeObject(regionInfo, Formatting.Indented);
            File.WriteAllText(jsonPath, json, Encoding.UTF8);
        }

        private void TryAutoLoadRegion()
        {
            if (string.IsNullOrEmpty(_videoPath)) return;

            try
            {
                string jsonPath = GetJsonFilePath();
                if (!File.Exists(jsonPath))
                    return; // Silent failure, do not show error

                LoadRegionFromFile(jsonPath, showMessage: false);
            }
            catch (Exception ex)
            {
                Logger.Log.Warn($"视频选区加载失败 {GetJsonFilePath()}: {ex.Message}");
                MessageBox.Show($"无法恢复选区，请重新框选或检查 {GetJsonFilePath()}：{ex.Message}", "视频",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void LoadRegion_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_videoPath))
            {
                MessageBox.Show("请先打开视频文件", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            try
            {
                string jsonPath = GetJsonFilePath();
                if (!File.Exists(jsonPath))
                {
                    MessageBox.Show($"Selection information file not found: {jsonPath}", "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                LoadRegionFromFile(jsonPath, showMessage: true);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to load selection information: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LoadRegionFromFile(string jsonPath, bool showMessage)
        {
            string json = File.ReadAllText(jsonPath, Encoding.UTF8);
            var regionInfo = JsonConvert.DeserializeObject<RegionInfo>(json);

            if (regionInfo == null) throw new InvalidDataException("选区文件为空。");

            // 验证视频路径是否匹配（允许文件名不同，但建议相同）
            if (!string.IsNullOrEmpty(regionInfo.VideoPath) &&
                System.IO.Path.GetFileName(regionInfo.VideoPath) != System.IO.Path.GetFileName(_videoPath))
            {
                if (showMessage)
                {
                    var result = MessageBox.Show(
                        $"The video file in the JSON is different from the currently opened video.\n" +
                        $"JSON: {System.IO.Path.GetFileName(regionInfo.VideoPath)}\n" +
                        $"Current: {System.IO.Path.GetFileName(_videoPath)}\n\n" +
                        $"Continue loading?",
                        "Question", MessageBoxButton.YesNo, MessageBoxImage.Question);

                    if (result != MessageBoxResult.Yes)
                        return;
                }
                else
                {
                    throw new InvalidDataException("选区文件对应其他视频。");
                }
            }

            var rect = ValidateRegion(regionInfo, _videoResolution);
            if (!string.IsNullOrEmpty(regionInfo.TimeCode))
            {
                double seconds = ParseTimeString(regionInfo.TimeCode);
                if (seconds < 0 || seconds >= _totalDurationSeconds)
                    throw new InvalidDataException("选区时间超出当前视频时长。");
                SeekPreview(seconds);
            }
            UpdateImageBounds();
            ShowRegion(rect);
            SelectedRegion = rect;
            Confirm.IsEnabled = Clear.IsEnabled = ProcessVideo.IsEnabled = true;
            if (showMessage)
                MessageBox.Show($"选区已加载：{rect}", "视频", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        internal static System.Drawing.Rectangle ValidateRegion(RegionInfo region, System.Drawing.Size size)
        {
            if (region.VideoWidth != size.Width || region.VideoHeight != size.Height)
                throw new InvalidDataException($"选区分辨率 {region.VideoWidth}×{region.VideoHeight} 与视频 {size.Width}×{size.Height} 不一致，请重新框选。");
            if (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0 ||
                region.Width > size.Width - region.X || region.Height > size.Height - region.Y)
                throw new InvalidDataException("选区越界或为空，请重新框选。");
            return new System.Drawing.Rectangle(region.X, region.Y, region.Width, region.Height);
        }

        private void ShowRegion(System.Drawing.Rectangle region)
        {
            double sx = _imageBounds.Width / _videoResolution.Width;
            double sy = _imageBounds.Height / _videoResolution.Height;
            double x = _imageBounds.Left + region.X * sx;
            double y = _imageBounds.Top + region.Y * sy;
            Canvas.SetLeft(SelectionRect, x);
            Canvas.SetTop(SelectionRect, y);
            SelectionRect.Width = region.Width * sx;
            SelectionRect.Height = region.Height * sy;
            SelectionRect.Visibility = Visibility.Visible;
            UpdateHandles();
            Confirm.IsEnabled = Clear.IsEnabled = true;
            if (sx > 0 && sy > 0) UpdateInfoDisplay(new System.Windows.Point(x, y));
        }

        internal System.Drawing.Rectangle GetSelectedRegionInVideoSpace()
        {
            if (SelectionRect.Visibility != Visibility.Visible)
                return new System.Drawing.Rectangle();

            // Use the calculated image boundaries
            if (_imageBounds.Width <= 0 || _imageBounds.Height <= 0)
            {
                UpdateImageBounds();
                if (_imageBounds.Width <= 0 || _imageBounds.Height <= 0) return System.Drawing.Rectangle.Empty;
            }

            // Calculate the scale ratio
            double scaleX = _videoResolution.Width / _imageBounds.Width;
            double scaleY = _videoResolution.Height / _imageBounds.Height;

            // Get the coordinates of the selection box relative to the image boundaries
            double selX = Canvas.GetLeft(SelectionRect) - _imageBounds.Left;
            double selY = Canvas.GetTop(SelectionRect) - _imageBounds.Top;
            double selW = SelectionRect.Width;
            double selH = SelectionRect.Height;

            // Convert back to the original video coordinates
            int x = (int)Math.Round(selX * scaleX);
            int y = (int)Math.Round(selY * scaleY);
            int w = (int)Math.Round(selW * scaleX);
            int h = (int)Math.Round(selH * scaleY);

            // Boundary protection
            x = Math.Max(0, Math.Min(x, _videoResolution.Width - 1));
            y = Math.Max(0, Math.Min(y, _videoResolution.Height - 1));
            w = Math.Max(1, Math.Min(w, _videoResolution.Width - x));
            h = Math.Max(1, Math.Min(h, _videoResolution.Height - y));

            return new System.Drawing.Rectangle(x, y, w, h);
        }

        private BitmapSource MatToBitmapSource(Mat mat)
        {
            if (mat == null || mat.Empty())
            {
                return null;
            }

            // 1. Determine the pixel format
            PixelFormat pixelFormat;

            // The Type of OpenCvSharp is usually:
            // CV_8UC1 (gray), CV_8UC3 (BGR), CV_8UC4 (BGRA)
            switch (mat.Type().ToString())
            {
                case "CV_8UC1":
                    pixelFormat = PixelFormats.Gray8;
                    break;
                case "CV_8UC3":
                    pixelFormat = PixelFormats.Bgr24; // OpenCV defaults to BGR
                    break;
                case "CV_8UC4":
                    pixelFormat = PixelFormats.Bgra32; // With Alpha channel
                    break;
                default:
                    throw new ArgumentException($"Unsupported Mat type: {mat.Type()}");
            }

            // 2. Calculate the image data size
            // stride (stride) = the number of bytes per row (including padding)
            int stride = (int)mat.Step();
            int size = (int)mat.Total() * mat.ElemSize();

            // 3. Create BitmapSource
            // Use the Create method to create directly from the memory pointer, avoiding the intermediate loss of converting to System.Drawing.Bitmap
            BitmapSource bitmapSource = BitmapSource.Create(
                mat.Width,
                mat.Height,
                96d, 96d, // DPI setting, usually set to 96
                pixelFormat,
                null, // Palette
                mat.Data, // Use the data pointer of the Mat directly
                size,
                stride
            );

            // 4. Freeze the object (important)
            // This allows the BitmapSource to be accessed by the UI thread after it is created in a non-UI thread
            bitmapSource.Freeze();

            return bitmapSource;
        }

        private async void ProcessVideo_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_videoPath))
            {
                MessageBox.Show("Please open the video file first", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (SelectedRegion.Width <= 0 || SelectedRegion.Height <= 0)
            {
                MessageBox.Show("Please select a valid region first", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (_matcher == null || !_matcher.Loaded)
            {
                MessageBox.Show("翻译字典尚未加载。请先在主设置窗口加载数据，再进行视频字幕提取。",
                    "无法匹配官方字幕", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!int.TryParse(DetectionFpsInput.Text, out int detectionFps) || detectionFps < 1 || detectionFps > 999 ||
                !int.TryParse(MinDurationMsInput.Text, out int minDurationMs) || minDurationMs < 1 || minDurationMs > 5000)
            {
                MessageBox.Show("检测帧率须为 1–999 的整数，最短时长须为 1–5000 毫秒的整数。", "视频",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Get the processing range
            bool limitToFirstMinute = ProcessFirstMinute.IsChecked == true;

            // Save recognition and dictionary-matched subtitles as two independent tracks.
            string videoDir = System.IO.Path.GetDirectoryName(_videoPath);
            string videoName = System.IO.Path.GetFileNameWithoutExtension(_videoPath);
            string originSrtPath = System.IO.Path.Combine(videoDir, $"{videoName}_origin.srt");
            string officialSrtPath = System.IO.Path.Combine(videoDir, $"{videoName}_official.srt");

            var path = _videoPath;
            var region = SelectedRegion;
            var matcher = _matcher;
            // Clear the previous subtitle list
            Subtitles.Clear();
            _currentSrtEntries.Clear();

            // Disable the processing button, show the progress panel
            ProcessVideo.IsEnabled = false;
            ProgressPanel.Visibility = Visibility.Visible;
            ProgressBar.Value = 0;
            ProgressStatusText.Text = "处理中...";
            ProgressStatusText.ToolTip = null;
            ExportSrtButton.Visibility = Visibility.Collapsed;

            bool completed = false;
            using var processing = new CancellationTokenSource();
            _processing = processing;
            RegionControls.IsEnabled = PreviewBorder.IsEnabled = AllowDrop = false;
            SubtitleListBox.IsEnabled = AddToSubtitleButton.IsEnabled = false;
            try
            {
                using var generator = new VideoProcessor(path, region, detectionFps, minDurationMs, limitToFirstMinute);
                // Capture the UI synchronization context so additions arrive in scan order.
                var progress = new Progress<ProgressInfo>(info =>
                {
                    if (completed || processing.IsCancellationRequested) return;
                    ProgressBar.Value = Math.Min(100, info.CurrentTime / info.TotalTime * 100);
                    ProgressSpeedText.Text = $"[x{info.SpeedRatio:F1}]";
                    ProgressSpeedText.Foreground = info.SpeedRatio > 1 ? System.Windows.Media.Brushes.Green : System.Windows.Media.Brushes.Red;
                    ProgressCurrentTimeText.Text = FormatTimeSpan(TimeSpan.FromSeconds(info.CurrentTime));
                    ProgressTotalTimeText.Text = FormatTimeSpan(TimeSpan.FromSeconds(info.TotalTime));
                    if (info.LatestSubtitle != null) UpsertMatchedSubtitle(info.LatestSubtitle);
                });
                var entries = await Task.Run(() => generator.GenerateSrt(engine, originSrtPath,
                    progress, matcher, officialSrtPath, processing.Token));
                if (processing.IsCancellationRequested) return;
                _currentSrtEntries.Clear();
                _currentSrtEntries.AddRange(entries);
                RefreshSubtitleList();
                int matched = entries.Count(x => !string.IsNullOrWhiteSpace(x.OfficialText));
                ProgressStatusText.Text = entries.Count == 0 ? "未识别到字幕，未写入文件"
                    : matched == 0 ? $"仅导出原文 {entries.Count} 条，官方字幕未更新"
                    : $"完成 {entries.Count} 条，官方匹配 {matched} 条";
                string detail = entries.Count == 0 ? "请检查识别区域和最短时长。"
                    : matched == 0 ? $"原文已写入 {originSrtPath}。请检查游戏和语言包。"
                    : $"{originSrtPath}\n{officialSrtPath}";
                ProgressStatusText.ToolTip = $"{detail}\n{generator.Statistics}";
                ProgressBar.Value = 100;
                ExportSrtButton.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                Logger.Log.Info($"视频处理完成，{ProgressStatusText.Text}。{detail}");
            }
            catch (OperationCanceledException) when (processing.IsCancellationRequested)
            {
                Logger.Log.Info("已取消视频字幕提取。");
            }
            catch (Exception ex)
            {
                Logger.Log.Error(ex);
                completed = true;
                Subtitles.Clear();
                _currentSrtEntries.Clear();
                ProgressStatusText.Text = "处理失败";
                MessageBox.Show($"视频处理失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                completed = true;
                RegionControls.IsEnabled = PreviewBorder.IsEnabled = AllowDrop = true;
                SubtitleListBox.IsEnabled = AddToSubtitleButton.IsEnabled = true;
                ProcessVideo.IsEnabled = !SelectedRegion.IsEmpty;
                _processing = null;
                if (processing.IsCancellationRequested) Close();
            }
        }

        private void UpsertMatchedSubtitle(SrtEntry matched)
        {
            int index = matched.Index - 1;
            if (index == _currentSrtEntries.Count)
            {
                _currentSrtEntries.Add(matched);
                Subtitles.Add(ToSubtitleItem(matched));
            }
            else
            {
                _currentSrtEntries[index] = matched;
                Subtitles[index] = ToSubtitleItem(matched);
            }
            SubtitleListBox.ScrollIntoView(Subtitles[index]);
        }

        private static string JoinSubtitleParts(string header, string content)
        {
            var parts = new[] { header, content }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim());
            return string.Join("\n", parts);
        }

        private SubtitleItem ToSubtitleItem(SrtEntry entry) =>
            new SubtitleItem
            {
                TimeRange = $"{FormatTimeSpan(entry.StartTime)} --> {FormatTimeSpan(entry.EndTime)}",
                RecognizedText = entry.Text,
                OfficialText = entry.OfficialText,
                MatchKey = entry.MatchKey,
                Lines = new List<string> { entry.Text, entry.OfficialText },
                StartTimeSeconds = entry.StartTime.TotalSeconds,
                EndTimeSeconds = entry.EndTime.TotalSeconds
            };

        private void RefreshSubtitleList()
        {
            Subtitles.Clear();
            foreach (var entry in _currentSrtEntries)
            {
                Subtitles.Add(ToSubtitleItem(entry));
            }

            if (SubtitleListBox.Items.Count > 0)
            {
                SubtitleListBox.ScrollIntoView(SubtitleListBox.Items[SubtitleListBox.Items.Count - 1]);
            }
        }

        private string FormatTimeSpan(TimeSpan span)
        {
            if (span.TotalHours >= 1)
            {
                return $"{(long)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}";
            }
            else
            {
                return $"{span.Minutes:D2}:{span.Seconds:D2}";
            }
        }

        private void SubtitleListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Check if the clicked object is a TextBox
            var source = e.OriginalSource as System.Windows.DependencyObject;
            while (source != null)
            {
                if (source is TextBox)
                {
                    // The clicked object is a TextBox, do not process the selection event, let the TextBox get the focus
                    _isEditingSubtitle = true;
                    return;
                }
                source = System.Windows.Media.VisualTreeHelper.GetParent(source);
            }
            _isEditingSubtitle = false;
        }

        private void SubtitleListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Avoid triggering a jump when editing
            if (e.AddedItems.Count == 0 || _isEditingSubtitle) return;

            if (SubtitleListBox.SelectedItem is SubtitleItem item && !string.IsNullOrEmpty(_videoPath))
            {
                // End is exclusive. Stay inside the subtitle, near its complete text.
                LoadFrameAtTime(Math.Max(item.StartTimeSeconds, item.EndTimeSeconds - 1.0 / _videoFps));
            }
        }

        private void SubtitleTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            var textBox = sender as TextBox;
            if (textBox == null) return;

            // Find the ListBoxItem upwards to get the SubtitleItem
            var parent = System.Windows.Media.VisualTreeHelper.GetParent(textBox);
            while (parent != null && !(parent is ListBoxItem))
            {
                parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
            }

            if (parent is ListBoxItem listBoxItem)
            {
                var subtitleItem = listBoxItem.DataContext as SubtitleItem;
                if (subtitleItem != null)
                {
                    bool isOfficial = string.Equals(textBox.Tag as string, "Official", StringComparison.Ordinal);
                    var subtitleIndex = Subtitles.IndexOf(subtitleItem);
                    if (subtitleIndex >= 0 && subtitleIndex < _currentSrtEntries.Count)
                    {
                        if (isOfficial)
                        {
                            subtitleItem.OfficialText = textBox.Text;
                            _currentSrtEntries[subtitleIndex].OfficialText = textBox.Text;
                        }
                        else
                        {
                            subtitleItem.RecognizedText = textBox.Text;
                            _currentSrtEntries[subtitleIndex].Text = textBox.Text;
                        }
                    }
                }
            }

            // Editing completed, reset the flag
            _isEditingSubtitle = false;
        }

        private void DeleteSubtitleMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (SubtitleListBox.SelectedItems.Count == 0)
            {
                return;
            }

            // Get all selected items, convert to SubtitleItem list
            var selectedItems = SubtitleListBox.SelectedItems.Cast<SubtitleItem>().ToList();

            if (selectedItems.Count == 0)
            {
                return;
            }

            // Get the indices to delete (from largest to smallest to avoid the problem of index change when deleting)
            var indicesToDelete = selectedItems
                .Select(item => Subtitles.IndexOf(item))
                .Where(index => index >= 0 && index < _currentSrtEntries.Count)
                .OrderByDescending(index => index)
                .ToList();

            if (indicesToDelete.Count == 0)
            {
                return;
            }

            // Confirm deletion
            string message = indicesToDelete.Count == 1
                ? "Are you sure you want to delete the selected subtitles?"
                : $"Are you sure you want to delete the selected {indicesToDelete.Count} subtitles?";

            if (MessageBox.Show(message, "Confirm deletion", MessageBoxButton.YesNo, MessageBoxImage.Question)
                != MessageBoxResult.Yes)
            {
                return;
            }

            // Delete from the back to avoid index change
            foreach (var index in indicesToDelete)
            {
                if (index >= 0 && index < Subtitles.Count)
                {
                    Subtitles.RemoveAt(index);
                }
                if (index >= 0 && index < _currentSrtEntries.Count)
                {
                    _currentSrtEntries.RemoveAt(index);
                }
            }

            // If the list is empty after deletion, hide the export button
            if (_currentSrtEntries.Count == 0)
            {
                ExportSrtButton.Visibility = Visibility.Collapsed;
            }

            // Update the indices of the subsequent items (if needed)
            // Note: The Index property of SubtitleItem will be recalculated when exporting, so it does not need to be updated here
        }

        private void ToggleSelectionButton_Click(object sender, RoutedEventArgs e)
        {
            _keepSelectionVisible = !_keepSelectionVisible;

            if (_keepSelectionVisible)
            {
                // Show the selection
                if (SelectedRegion.Width > 0 && SelectedRegion.Height > 0)
                {
                    UpdateImageBounds();
                    ShowRegion(SelectedRegion);
                }
                else if (SelectionRect.Visibility == Visibility.Collapsed)
                {
                    // If there is no selection, prompt the user
                    MessageBox.Show("Please select a region first", "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                    _keepSelectionVisible = false;
                    ToggleSelectionButton.Content = "显示选区";
                    return;
                }
                ToggleSelectionButton.Content = "隐藏选区";
            }
            else
            {
                HideSelection();
                ToggleSelectionButton.Content = "显示选区";
            }
        }

        private void ExportSrtButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentSrtEntries.Count == 0)
            {
                MessageBox.Show("No subtitles to export", "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Subtitle file|*.srt|All files|*.*",
                FileName = System.IO.Path.GetFileNameWithoutExtension(_videoPath) + "_origin.srt"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    string selectedDirectory = System.IO.Path.GetDirectoryName(dialog.FileName);
                    string selectedName = System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
                    string baseName = selectedName.EndsWith("_origin", StringComparison.OrdinalIgnoreCase)
                        ? selectedName.Substring(0, selectedName.Length - "_origin".Length)
                        : selectedName;
                    string originPath = System.IO.Path.Combine(selectedDirectory, baseName + "_origin.srt");
                    string officialPath = System.IO.Path.Combine(selectedDirectory, baseName + "_official.srt");

                    VideoProcessor.WriteTracks(originPath, officialPath, _currentSrtEntries);
                    string result = _currentSrtEntries.Any(entry => !string.IsNullOrWhiteSpace(entry.OfficialText))
                        ? $"字幕已分别导出：\n{originPath}\n{officialPath}"
                        : $"原文已导出：\n{originPath}\n没有匹配到官方字幕，官方字幕文件未更新。请检查游戏和语言包。";
                    MessageBox.Show(result, "字幕导出",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Export failed: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void StartOcrProcessing()
        {
            // Keep this method for backward compatibility, but actually use ProcessVideo_Click
            ProcessVideo_Click(null, null);
        }

        private void ManualMatchButton_Click(object sender, RoutedEventArgs e)
        {
            string input = ManualInputTextBox.Text?.Trim();
            ManualMatchResultTextBox.Clear();
            ManualOutputTextBox.Text = string.Empty;

            if (string.IsNullOrEmpty(input))
            {
                return;
            }

            if (_matcher == null || !_matcher.Loaded)
            {
                MessageBox.Show("The translation dictionary is not loaded, please load the data in the main settings window first, then open the video extraction window.", "Note",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                string key;
                MatchResult match = _matcher.FindMatchWithHeaderSeparated(input, out key);
                string result = JoinSubtitleParts(match.Header, match.Content);
                string officialText = JoinSubtitleParts(match.MatchedHeader, match.MatchedContent);

                if (string.IsNullOrEmpty(officialText))
                {
                    ManualMatchResultTextBox.Text = string.Empty;
                    ManualOutputTextBox.Text = "No matching result found.";
                    ManualOutputTextBox.ToolTip = null;
                }
                else
                {
                    ManualOutputTextBox.Text = result;
                    ManualMatchResultTextBox.Text = officialText;
                    ManualOutputTextBox.ToolTip = $"匹配键：{officialText.Replace("\n", " / ")}";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Matching failed: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void AddToSubtitleButton_Click(object sender, RoutedEventArgs e)
        {
            string recognizedText = ManualInputTextBox.Text?.Trim();
            string officialText = ManualMatchResultTextBox.Text?.Trim();

            if (string.IsNullOrEmpty(recognizedText) || string.IsNullOrEmpty(officialText))
            {
                MessageBox.Show("Please match first, ensure there is a valid output result before adding to the subtitle.", "Note",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.IsNullOrEmpty(_videoPath))
            {
                MessageBox.Show("Please open the video file first.", "Note",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Use the current video playback time as the start time
            double startTime = _currentTimeSeconds;
            // Default duration set to 3 seconds (can be adjusted as needed)
            double duration = 3.0;
            double endTime = startTime + duration;

            // Ensure the time does not exceed the total duration of the video
            if (endTime > _totalDurationSeconds && _totalDurationSeconds > 0)
            {
                endTime = _totalDurationSeconds;
            }

            try
            {
                var entry = new SrtEntry
                {
                    StartTime = TimeSpan.FromSeconds(startTime),
                    EndTime = TimeSpan.FromSeconds(endTime),
                    Text = recognizedText,
                    OfficialText = officialText,
                    MatchKey = officialText
                };

                // Find insert position based on time so list stays sorted
                int insertIndex = _currentSrtEntries.FindIndex(e =>
                    e.StartTime > entry.StartTime ||
                    (Math.Abs(e.StartTime.TotalSeconds - entry.StartTime.TotalSeconds) < 0.0001 &&
                     e.EndTime > entry.EndTime));

                if (insertIndex < 0)
                {
                    _currentSrtEntries.Add(entry);
                }
                else
                {
                    _currentSrtEntries.Insert(insertIndex, entry);
                }

                // Reassign indices for all entries (index is only used when exporting)
                for (int i = 0; i < _currentSrtEntries.Count; i++)
                {
                    _currentSrtEntries[i].Index = i + 1;
                }

                RefreshSubtitleList();

                // Automatically scroll to the last added subtitle
                if (SubtitleListBox.Items.Count > 0)
                {
                    SubtitleListBox.ScrollIntoView(SubtitleListBox.Items[SubtitleListBox.Items.Count - 1]);
                    SubtitleListBox.SelectedIndex = SubtitleListBox.Items.Count - 1;
                }

                // Show the export button (if there are subtitles)
                if (_currentSrtEntries.Count > 0)
                {
                    ExportSrtButton.Visibility = Visibility.Visible;
                }

                // Update the time information display
                ManualMatchTimeInfo.Text = $"Time axis: {FormatTimeString(startTime)} --> {FormatTimeString(endTime)} (已添加识别/官方双行字幕)";

                MessageBox.Show($"Subtitle added to the time axis: {FormatTimeString(startTime)} --> {FormatTimeString(endTime)}", "Success",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to add subtitle: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
