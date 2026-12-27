using OpenCvSharp;
using PaddleOCRSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Linq;
using GI_Subtitles.Services.Translation;
using Newtonsoft.Json;
using GI_Subtitles.Models;
using GI_Subtitles.Core.Config;

namespace GI_Subtitles.Services.Video
{
    /// <summary>
    /// Video processor for extracting subtitles from video files
    /// </summary>
    internal class VideoProcessor : IDisposable
    {
        private readonly string _videoPath;
        private readonly OpenCvSharp.Rect _ocrRegion;
        private readonly double _detectionFps;
        private readonly int _minDurationMs;
        private readonly bool _limitToFirstMinute;

        public int Samples { get; private set; }
        public int Attempts { get; private set; }
        public int Retries { get; private set; }
        public int EmptyResults { get; private set; }
        public string Statistics => $"采样 {Samples} 帧，OCR {Attempts} 次（含补识别 {Retries} 次），空结果 {EmptyResults} 次";

        public VideoProcessor(string videoPath, System.Drawing.Rectangle ocrRegion, int detectionFps = 5,
            int minDurationMs = 200, bool limitToFirstMinute = false, bool debugMode = false)
        {
            _videoPath = videoPath ?? throw new ArgumentNullException(nameof(videoPath));
            _ocrRegion = new OpenCvSharp.Rect(ocrRegion.X, ocrRegion.Y, ocrRegion.Width, ocrRegion.Height);
            if (detectionFps <= 0) throw new ArgumentOutOfRangeException(nameof(detectionFps));
            if (minDurationMs < 0) throw new ArgumentOutOfRangeException(nameof(minDurationMs));
            _detectionFps = detectionFps;
            _minDurationMs = minDurationMs;
            _limitToFirstMinute = limitToFirstMinute;
        }

        public VideoProcessor(string videoPath, System.Drawing.Rectangle ocrRegion, double intervalSeconds, bool limitToFirstMinute = false)
            : this(videoPath, ocrRegion, 5, 100, limitToFirstMinute)
        {
            if (!(intervalSeconds > 0) || double.IsInfinity(intervalSeconds))
                throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
            _detectionFps = 1.0 / intervalSeconds;
        }

        // PosMsec is an integer in OpenCvSharp. Get preserves the fractional
        // milliseconds needed at frame boundaries (e.g. 1000/60 ms).
        internal static double FrameSeconds(VideoCapture capture) =>
            capture.Get(VideoCaptureProperties.PosMsec) / 1000.0;

        internal sealed class SampleClock
        {
            private readonly double _fps, _rate;
            private double _lastPts = -1;
            private double _estimate = -1;
            private double _previous = -1;
            private double _next;
            private bool _reportedMissingTime;

            public SampleClock(double fps, double rate)
            {
                _fps = fps;
                _rate = rate;
            }

            public bool Advance(double pts, out double seconds)
            {
                if (pts >= 0 && pts > _lastPts && !double.IsInfinity(pts))
                    _estimate = _lastPts = pts;
                else
                {
                    // Some decoders report a constant zero or repeat the previous
                    // PTS. Continue from the last decoded time, never index / fps.
                    _estimate = _estimate < 0 ? 0 : _estimate + 1 / _fps;
                    if (!_reportedMissingTime)
                    {
                        Common.Logger.Log.Warn($"视频帧时间戳缺失或未递增，从 {_estimate:F3} 秒起按 {_fps:F3} FPS 估算异常帧。");
                        _reportedMissingTime = true;
                    }
                }
                // On a high-rate stretch of a VFR video the estimate can be ahead
                // of the next real PTS. Wait for it to catch up, without extrapolating
                // more frames from the overshoot or revisiting any sample slot.
                seconds = _previous = Math.Max(_previous, _estimate);
                // One frame per absolute time interval, even when the source
                // switches frame rates or skips several intervals at once.
                double slot = Math.Floor(seconds * _rate + 1e-7);
                if (slot < _next) return false;
                _next = slot + 1;
                return true;
            }
        }

        public List<SrtEntry> GenerateSrt(PaddleOCREngine engine, string outputSrtPath,
            IProgress<ProgressInfo> progress = null, OptimizedMatcher matcher = null,
            string officialPath = null, CancellationToken cancellation = default)
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine));
            return Extract(frame => engine.DetectTextFromMat(frame)?.Text, outputSrtPath, progress, matcher, officialPath, cancellation);
        }

        internal List<SrtEntry> Extract(Func<Mat, string> recognize, string outputSrtPath,
            IProgress<ProgressInfo> progress = null, OptimizedMatcher matcher = null,
            string officialPath = null, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!File.Exists(_videoPath)) throw new FileNotFoundException("Video file not found.", _videoPath);
            using var capture = new VideoCapture(_videoPath);
            if (!capture.IsOpened()) throw new InvalidOperationException("Cannot open video file.");
            double fps = capture.Fps;
            long count = (long)capture.FrameCount;
            if (!(fps > 0) || double.IsInfinity(fps) || count <= 0)
                throw new InvalidDataException("无法读取视频帧率或时长。");
            double duration = Math.Min(count / fps, _limitToFirstMinute ? 60 : double.MaxValue);
            Samples = Attempts = Retries = EmptyResults = 0;
            var watch = Stopwatch.StartNew();
            var entries = new List<SrtEntry>();
            using var frame = new Mat();
            using var segment = new SubtitleSegment();
            void Report(double time, SrtEntry latest = null, bool finished = false)
            {
                progress?.Report(new ProgressInfo
                {
                    CurrentTime = time, TotalTime = duration,
                    SpeedRatio = time / Math.Max(watch.Elapsed.TotalSeconds, 0.001),
                    LatestSubtitle = latest, IsFinished = finished
                });
            }

            void Flush(double end)
            {
                if (!segment.Active || (end - segment.Start) * 1000 + 1e-6 < _minDurationMs) return;
                // One frame between cuts is not evidence of a stable line.
                if (segment.FrameCount == 1 && _minDurationMs >= 1000 / Math.Min(_detectionFps, fps)) return;
                SrtEntry Read(Mat candidate)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Attempts++;
                    string text;
                    try { text = recognize(candidate)?.Trim(); }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException($"OCR 失败，视频位置 {TimeSpan.FromSeconds(segment.Start)}：{ex.Message}", ex);
                    }
                    if (string.IsNullOrEmpty(text)) EmptyResults++;
                    return Recognized(text, matcher);
                }

                var best = segment.Recognize(Read, matcher != null, () => Retries++);
                if (best == null) return;
                best.StartTime = TimeSpan.FromSeconds(segment.Start);
                best.EndTime = TimeSpan.FromSeconds(end);
                var entry = AddOrMerge(entries, best);
                Report(end, entry);
            }

            var clock = new SampleClock(fps, _detectionFps);
            for (long index = 0; index < count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!capture.Grab())
                    throw new InvalidDataException($"视频提前结束，无法读取第 {index + 1}/{count} 帧。");
                bool sample = clock.Advance(FrameSeconds(capture), out double time);
                if (_limitToFirstMinute && time >= 60)
                {
                    duration = 60;
                    break;
                }
                if (time >= duration)
                    duration = Math.Min(time + 1 / fps, _limitToFirstMinute ? 60 : double.MaxValue);
                if (!sample) continue;
                if (!capture.Retrieve(frame) || frame.Empty())
                    throw new InvalidDataException($"无法解码第 {index + 1} 帧。");
                if (_ocrRegion.X < 0 || _ocrRegion.Y < 0 || _ocrRegion.Width <= 0 || _ocrRegion.Height <= 0 ||
                    _ocrRegion.Width > frame.Width - _ocrRegion.X || _ocrRegion.Height > frame.Height - _ocrRegion.Y)
                    throw new InvalidDataException("识别区域超出视频范围，请重新框选。");
                using var roi = new Mat(frame, _ocrRegion);
                segment.Accept(roi, time, Flush);
                Samples++;
                if (Samples % 10 == 0) Report(time);
            }
            Flush(duration);
            WriteTracks(outputSrtPath, officialPath, entries, cancellation);
            Report(duration, null, true);
            Common.Logger.Log.Info($"视频提取完成：{Statistics}，字幕 {entries.Count} 条，耗时 {watch.Elapsed.TotalSeconds:F1}s");
            return entries;
        }

        internal static SrtEntry Recognized(string text, OptimizedMatcher matcher)
        {
            if (string.IsNullOrWhiteSpace(text) || !text.Any(char.IsLetter)) return null;
            // A level indicator next to a health fraction is HUD, not a spoken line.
            if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(?i)^\s*(?:\d+\s*%\s*)?lv\.?\s*\d+\s+\d+\s*/\s*\d+\s*$")) return null;
            var entry = new SrtEntry { Text = text };
            if (matcher == null) return entry;
            var match = matcher.FindMatchWithHeaderSeparated(text, out string key);
            // A speaker name on its own does not establish a dialogue match.
            if (!string.IsNullOrWhiteSpace(match.MatchedContent))
            {
                entry.OfficialText = string.IsNullOrWhiteSpace(match.MatchedHeader)
                    ? match.MatchedContent : match.MatchedHeader + "\n" + match.MatchedContent;
                entry.MatchKey = entry.OfficialText;
            }
            return entry;
        }

        internal static SrtEntry AddOrMerge(List<SrtEntry> entries, SrtEntry item)
        {
            var last = entries.LastOrDefault();
            bool extendsSpeaker = last != null && (last.EndTime - last.StartTime).TotalSeconds <= 1 &&
                item.Text.StartsWith(last.Text + "\n", StringComparison.Ordinal);
            if (last != null && (item.StartTime - last.EndTime).TotalSeconds <= 0.45 &&
                (item.Text == last.Text || extendsSpeaker ||
                 (!string.IsNullOrEmpty(item.OfficialText) && item.OfficialText == last.OfficialText)))
            {
                // Replace rather than mutate the instance already sent to the UI thread.
                item.StartTime = last.StartTime;
                if (last.Text.Length > item.Text.Length) item.Text = last.Text;
                item.Index = last.Index;
                entries[entries.Count - 1] = item;
            }
            else
            {
                item.Index = entries.Count + 1;
                entries.Add(item);
            }
            return item;
        }

        // Subtitles grow a few characters at a time. Compare with the richest frame so far:
        // additions extend a line; disappearance of the existing strokes signals a new line.
        internal sealed class SubtitleSegment : IDisposable
        {
            private const double CutRatio = 0.42;
            private readonly Mat _gray = new Mat();
            private readonly Mat _mask = new Mat();
            private readonly Mat _contrast = new Mat();
            private readonly Mat _peakMask = new Mat();
            private readonly Mat _difference = new Mat();
            private readonly Mat _peakRows = new Mat();
            private readonly Mat _lostRows = new Mat();
            private readonly Mat _peak = new Mat();
            private readonly Mat _last = new Mat();
            private int _peakInk;
            private bool _hasAlternative;
            public int FrameCount { get; private set; }
            public bool Active => _peakInk > 0;
            public double Start { get; private set; }

            public void Accept(Mat roi, double time, Action<double> flush)
            {
                Cv2.CvtColor(roi, _gray, ColorConversionCodes.BGR2GRAY);
                Cv2.Threshold(_gray, _mask, 220, 255, ThresholdTypes.Binary);
                int ink = Cv2.CountNonZero(_mask);
                int floor = Math.Max(8, roi.Width * roi.Height / 4000);
                if (ink <= roi.Width * roi.Height * 0.25)
                {
                    int side = Math.Max(9, (roi.Height / 12) | 1);
                    Cv2.Blur(_gray, _difference, new Size(side, side));
                    Cv2.Subtract(_gray, _difference, _difference);
                    Cv2.Threshold(_difference, _difference, 72, 255, ThresholdTypes.Binary);
                    // Reject saturated UI accents (e.g. a gold name above a blank line).
                    Cv2.InRange(roi, Scalar.All(100), Scalar.All(255), _contrast);
                    Cv2.BitwiseAnd(_difference, _contrast, _contrast);
                    if (ink < floor)
                    {
                        _contrast.CopyTo(_mask);
                        ink = Cv2.CountNonZero(_mask);
                    }
                    else ink += AddDimLines(floor);
                }
                if (Active)
                {
                    Cv2.Subtract(_peakMask, _mask, _difference);
                    int lost = Cv2.CountNonZero(_difference);
                    // A cut to a bright scene can cover most of the old glyphs with white
                    // pixels, so lost strokes alone cannot detect a flash.
                    bool flash = ink > roi.Width * roi.Height * 0.25 && ink > _peakInk * 2;
                    if (ink < floor || flash || lost > _peakInk * CutRatio ||
                        (FrameCount >= 2 && lost >= floor && ReplyChangedBelowSpeaker(floor)))
                    {
                        flush(time);
                        _peakInk = 0;
                        _hasAlternative = false;
                    }
                }
                if (ink < floor) return;
                if (!Active)
                {
                    Start = time;
                    FrameCount = 0;
                }
                FrameCount++;
                if (ink > _peakInk)
                {
                    if (Active && _peakInk >= ink * 0.75)
                    {
                        _peak.CopyTo(_last);
                        _hasAlternative = true;
                    }
                    else _hasAlternative = false;
                    roi.CopyTo(_peak);
                    _mask.CopyTo(_peakMask);
                    _peakInk = ink;
                }
                else if (ink >= _peakInk * 0.75)
                {
                    roi.CopyTo(_last);
                    _hasAlternative = true;
                }
            }

            // A bright speaker or HUD can share the ROI with a dim reply. Only
            // supplement distinct, text-shaped bands with no white strokes.
            // Mixing background edges into a white line breaks typewriter growth.
            private int AddDimLines(int floor)
            {
                Cv2.Reduce(_contrast, _peakRows, ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32S);
                Cv2.Reduce(_mask, _lostRows, ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32S);
                int added = 0, height = 0, total = 0;
                bool hasWhite = false;
                for (int y = 0; y <= _contrast.Rows; y++)
                {
                    int row = y < _contrast.Rows ? _peakRows.At<int>(y, 0) : 0;
                    if (row > 0)
                    {
                        height++;
                        total += row / 255;
                        hasWhite |= _lostRows.At<int>(y, 0) > 0;
                        continue;
                    }
                    if (!hasWhite && height >= 3 && total >= floor)
                    {
                        using var candidate = _contrast.RowRange(y - height, y);
                        int width = Cv2.BoundingRect(candidate).Width;
                        if (width >= height / 2.0 && total >= width * height * 0.1)
                        {
                            using var target = _mask.RowRange(y - height, y);
                            candidate.CopyTo(target);
                            added += total;
                        }
                    }
                    height = total = 0;
                    hasWhite = false;
                }
                return added;
            }

            private bool ReplyChangedBelowSpeaker(int floor)
            {
                // A long static name can outweigh every stroke of a short reply.
                // Compare each occupied band independently; additions to a growing
                // line don't count as lost strokes. Keep the whole ROI for recognition.
                Cv2.Reduce(_peakMask, _peakRows, ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32S);
                Cv2.Reduce(_difference, _lostRows, ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32S);
                bool stableHeader = false;
                int total = 0, lost = 0, height = 0;
                for (int y = 0; y <= _peakRows.Rows; y++)
                {
                    int row = y < _peakRows.Rows ? _peakRows.At<int>(y, 0) : 0;
                    if (row > 0)
                    {
                        total += row / 255;
                        lost += _lostRows.At<int>(y, 0) / 255;
                        height++;
                        continue;
                    }
                    if (height >= 3 && total >= floor && stableHeader && lost > total * CutRatio)
                    {
                        // An isolated moving edge or a fading HUD isn't a second
                        // reply. Require a text-shaped band and replacement strokes.
                        using var oldLine = _peakMask.RowRange(y - height, y);
                        using var newLine = _mask.RowRange(y - height, y);
                        int width = Cv2.BoundingRect(oldLine).Width;
                        int current = Cv2.CountNonZero(newLine);
                        int added = current - (total - lost);
                        if (width >= height / 2.0 && total >= width * height * 0.05 &&
                            current >= floor && added > current * CutRatio) return true;
                    }
                    if (height >= 3 && total >= floor && lost <= total * 0.1) stableHeader = true;
                    total = lost = height = 0;
                }
                return false;
            }

            public SrtEntry Recognize(Func<Mat, SrtEntry> read, bool matching, Action retry)
            {
                var best = read(_peak);
                if (!_hasAlternative || (best != null && (matching
                    ? !string.IsNullOrEmpty(best.OfficialText) : best.Text.Length >= 12))) return best;
                retry();
                var other = read(_last);
                if (other == null) return best;
                return best == null || !string.IsNullOrEmpty(other.OfficialText) ||
                    other.Text.Length > best.Text.Length ? other : best;
            }

            public void Dispose()
            {
                _gray.Dispose();
                _mask.Dispose();
                _contrast.Dispose();
                _peakMask.Dispose();
                _difference.Dispose();
                _peakRows.Dispose();
                _lostRows.Dispose();
                _peak.Dispose();
                _last.Dispose();
            }
        }

        // Stage both tracks before replacing either. Keep the old original until
        // the second replacement succeeds, including when another app holds it open.
        internal static void WriteTracks(string origin, string official, IReadOnlyCollection<SrtEntry> entries,
            CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (official != null && string.Equals(Path.GetFullPath(origin), Path.GetFullPath(official),
                StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("原文和官方字幕不能使用同一文件。");

            // A scan with no dialogue is valid. Never publish a BOM-only file over
            // a previous export, including a previously matched official track.
            if (entries.Count == 0)
            {
                Common.Logger.Log.Warn($"未识别到字幕，未写入任何文件。请检查识别区域和最短时长。目标文件 {origin}");
                return;
            }
            if (!entries.Any(entry => !string.IsNullOrWhiteSpace(entry.Text)))
                throw new InvalidDataException("没有可导出的原文，请检查识别结果。");
            if (official != null && !entries.Any(entry => !string.IsNullOrWhiteSpace(entry.OfficialText)))
            {
                Common.Logger.Log.Warn($"没有匹配到官方字幕，未更新 {official}。请检查游戏和语言包。");
                official = null;
            }

            string suffix = "." + Guid.NewGuid().ToString("N");
            string first = origin + suffix + ".tmp";
            string second = official == null ? null : official + suffix + ".tmp";
            string backup = origin + suffix + ".bak";
            try
            {
                WriteTrack(first, entries, false, cancellation);
                if (second != null) WriteTrack(second, entries, true, cancellation);

                bool existed = File.Exists(origin);
                // Both writers have flushed and closed. Once the first file is
                // published, finish the pair or roll back on I/O failure.
                cancellation.ThrowIfCancellationRequested();
                if (existed) File.Replace(first, origin, backup);
                else File.Move(first, origin);
                try
                {
                    if (second != null)
                    {
                        if (File.Exists(official)) File.Replace(second, official, null);
                        else File.Move(second, official);
                    }
                }
                catch (Exception writeError)
                {
                    try
                    {
                        if (existed) File.Replace(backup, origin, null);
                        else File.Delete(origin);
                    }
                    catch (Exception rollbackError)
                    {
                        throw new IOException($"字幕保存和回滚均失败，请检查 {origin} 和备份 {backup}。",
                            new AggregateException(writeError, rollbackError));
                    }
                    throw;
                }
                if (existed) Cleanup(backup);
            }
            finally
            {
                Cleanup(first);
                if (second != null) Cleanup(second);
            }
        }

        private static void Cleanup(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) { Common.Logger.Log.Warn($"无法清理字幕临时文件 {path}: {ex.Message}"); }
        }

        private static void WriteTrack(string path, IReadOnlyCollection<SrtEntry> entries, bool official,
            CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            using var writer = new StreamWriter(path, false, Encoding.UTF8);
            int index = 1;
            foreach (var entry in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                string text = official ? entry.OfficialText : entry.Text;
                if (string.IsNullOrWhiteSpace(text)) continue;
                writer.WriteLine(index++);
                writer.WriteLine($"{Timestamp(entry.StartTime)} --> {Timestamp(entry.EndTime)}");
                writer.WriteLine(text);
                writer.WriteLine();
            }
        }

        private static string Timestamp(TimeSpan time) =>
            $"{(long)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2},{time.Milliseconds:D3}";

        public void Dispose()
        {
        }

        internal static Mat ReplaceRoiFrame(Mat previousFrame, Mat source, OpenCvSharp.Rect region)
        {
            previousFrame?.Dispose();
            return new Mat(source, region);
        }
    }

    /// <summary>
    /// Video processing tool class
    /// </summary>
    public static class VideoProcessorHelper
    {
        /// <summary>
        /// Automatically process demo video for performance evaluation
        /// </summary>
        public static void ProcessDemoVideo(string videoPath, string regionJsonPath, PaddleOCREngine engine, Action onComplete = null)
        {
            try
            {
                Console.WriteLine("=== Start processing demo video ===");
                Console.WriteLine($"Video path: {videoPath}");
                Console.WriteLine($"Region configuration: {regionJsonPath}");

                // Read region information
                string json = File.ReadAllText(regionJsonPath, Encoding.UTF8);
                var regionInfo = JsonConvert.DeserializeObject<RegionInfo>(json);

                if (regionInfo == null)
                {
                    Console.WriteLine("Error: Unable to parse region configuration file");
                    return;
                }

                Console.WriteLine($"Region: X={regionInfo.X}, Y={regionInfo.Y}, W={regionInfo.Width}, H={regionInfo.Height}");
                Console.WriteLine($"Video resolution: {regionInfo.VideoWidth}x{regionInfo.VideoHeight}");

                // Create region rectangle
                var ocrRegion = new System.Drawing.Rectangle(
                    regionInfo.X,
                    regionInfo.Y,
                    regionInfo.Width,
                    regionInfo.Height
                );

                // Read parameters from configuration
                int detectionFps = Config.Get<int>("SubtitleDetectionFps", 5);
                int minDurationMs = Config.Get<int>("SubtitleMinDurationMs", 200);
                bool debugMode = Config.Get<bool>("SubtitleDebugMode", false); // Debug mode: only execute the first stage

                Console.WriteLine($"Detection frequency: {detectionFps} FPS");
                Console.WriteLine($"Minimum duration: {minDurationMs} ms");
                if (debugMode)
                {
                    Console.WriteLine($"Debug mode: enabled (only execute the first stage fast scan)");
                }

                // Generate output file path
                string videoDir = Path.GetDirectoryName(videoPath);
                string videoName = Path.GetFileNameWithoutExtension(videoPath);
                string srtPath = Path.Combine(videoDir, $"{videoName}.srt");

                // Get video information (for performance statistics)
                double videoDurationSeconds = 0;
                try
                {
                    using (var capture = new OpenCvSharp.VideoCapture(videoPath))
                    {
                        if (capture.IsOpened())
                        {
                            var fps = capture.Fps;
                            var totalFrames = (long)capture.Get(OpenCvSharp.VideoCaptureProperties.FrameCount);
                            videoDurationSeconds = totalFrames / fps;
                            Console.WriteLine($"Video duration: {videoDurationSeconds:F2} seconds ({videoDurationSeconds / 60:F2} minutes)");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Warning: Unable to get video information: {ex.Message}");
                }

                // Create processor
                var processor = new VideoProcessor(
                    videoPath,
                    ocrRegion,
                    detectionFps: detectionFps,
                    minDurationMs: minDurationMs,
                    limitToFirstMinute: false,
                    debugMode: debugMode
                );

                // Start timing
                var stopwatch = Stopwatch.StartNew();
                Console.WriteLine("\nStart extracting subtitles...");

                // Process video
                var entries = processor.GenerateSrt(engine, srtPath);
                if (entries.Count == 0)
                    throw new InvalidDataException("未识别到字幕，未写入文件。请检查视频识别区域和最短时长。");

                // Stop timing
                stopwatch.Stop();

                // Output results
                Console.WriteLine("\n=== Processing completed ===");
                Console.WriteLine($"Output file: {srtPath}");
                Console.WriteLine($"Total time: {stopwatch.Elapsed.TotalSeconds:F2} seconds ({stopwatch.ElapsedMilliseconds} milliseconds)");

                if (videoDurationSeconds > 0)
                {
                    double speedRatio = videoDurationSeconds / stopwatch.Elapsed.TotalSeconds;
                    Console.WriteLine($"Processing speed: {speedRatio:F2}x (real-time speed of {speedRatio:F2} times)");
                    Console.WriteLine($"Average speed: {stopwatch.Elapsed.TotalSeconds / (videoDurationSeconds / 60):F2} seconds/minute video");
                }
                Console.WriteLine("==================\n");

                // Check if the output file exists
                if (File.Exists(srtPath))
                {
                    var fileInfo = new FileInfo(srtPath);
                    Console.WriteLine($"SRT file size: {fileInfo.Length} bytes");

                    // Count subtitle entries (SRT format: index, time range, text, empty line)
                    var lines = File.ReadAllLines(srtPath);
                    int entryCount = 0;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        // Check if it is a index line (pure number)
                        if (int.TryParse(lines[i].Trim(), out int index) && index > 0)
                        {
                            entryCount++;
                        }
                    }
                    Console.WriteLine($"Subtitle entries: {entryCount}");
                }

                // Call the completion callback
                onComplete?.Invoke();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\nError: {ex.Message}");
                Console.WriteLine($"Stack trace: {ex.StackTrace}");
                Common.Logger.Log.Error(ex);
                throw; // Rethrow the exception, let the caller handle it
            }
        }
    }
}
