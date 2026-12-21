using OpenCvSharp;
using PaddleOCRSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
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

        // Round absolute sample positions, not a fixed stride. This avoids drift at 23.976/29.97 fps.
        internal static long SampleIndex(int sample, double fps, double rate) =>
            (long)Math.Round(sample * (fps / Math.Min(fps, rate)));

        public List<SrtEntry> GenerateSrt(PaddleOCREngine engine, string outputSrtPath,
            IProgress<ProgressInfo> progress = null, OptimizedMatcher matcher = null)
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine));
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
                    Attempts++;
                    string text;
                    try { text = engine.DetectTextFromMat(candidate)?.Text?.Trim(); }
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

            long next = 0;
            double time = 0;
            for (long index = 0; index < count && index / fps < duration; index++)
            {
                if (!capture.Grab())
                    throw new InvalidDataException($"视频提前结束，无法读取第 {index + 1}/{count} 帧。");
                if (index != next) continue;
                if (!capture.Retrieve(frame) || frame.Empty())
                    throw new InvalidDataException($"无法解码第 {index + 1} 帧。");
                if (_ocrRegion.X < 0 || _ocrRegion.Y < 0 || _ocrRegion.Width <= 0 || _ocrRegion.Height <= 0 ||
                    _ocrRegion.Right > frame.Width || _ocrRegion.Bottom > frame.Height)
                    throw new InvalidDataException("识别区域超出视频范围，请重新框选。");
                double pts = capture.PosMsec / 1000;
                time = pts > time && pts < duration ? pts : index / fps;
                using var roi = new Mat(frame, _ocrRegion);
                segment.Accept(roi, time, Flush);
                next = SampleIndex(++Samples, fps, _detectionFps);
                if (Samples % 10 == 0) Report(time);
            }
            Flush(duration);
            WriteSrtFile(outputSrtPath, entries);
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
            private readonly Mat _mask = new Mat();
            private readonly Mat _peakMask = new Mat();
            private readonly Mat _difference = new Mat();
            private readonly Mat _peak = new Mat();
            private readonly Mat _last = new Mat();
            private int _peakInk;
            private bool _hasAlternative;
            public int FrameCount { get; private set; }
            public bool Active => _peakInk > 0;
            public double Start { get; private set; }

            public void Accept(Mat roi, double time, Action<double> flush)
            {
                Cv2.CvtColor(roi, _mask, ColorConversionCodes.BGR2GRAY);
                Cv2.Threshold(_mask, _mask, 220, 255, ThresholdTypes.Binary);
                int ink = Cv2.CountNonZero(_mask);
                int floor = Math.Max(8, roi.Width * roi.Height / 4000);
                if (Active)
                {
                    Cv2.Absdiff(_peakMask, _mask, _difference);
                    int lost = (Cv2.CountNonZero(_difference) + _peakInk - ink) / 2;
                    // A cut to a bright scene can cover most of the old glyphs with white
                    // pixels, so lost strokes alone cannot detect a flash.
                    bool flash = ink > roi.Width * roi.Height * 0.25 && ink > _peakInk * 2;
                    if (ink < floor || flash || lost > _peakInk * 0.42)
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
                _mask.Dispose();
                _peakMask.Dispose();
                _difference.Dispose();
                _peak.Dispose();
                _last.Dispose();
            }
        }

        private void WriteSrtFile(string path, List<SrtEntry> entries)
        {
            using var writer = new StreamWriter(path, false, Encoding.UTF8);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                writer.WriteLine(i + 1);
                writer.WriteLine($"{entry.StartTime:hh\\:mm\\:ss\\,fff} --> {entry.EndTime:hh\\:mm\\:ss\\,fff}");
                writer.WriteLine(entry.Text);
                writer.WriteLine();
            }
        }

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
                processor.GenerateSrt(engine, srtPath);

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
