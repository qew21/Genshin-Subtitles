using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
using GI_Subtitles.Models;
using GI_Subtitles.Services.OCR;
using GI_Subtitles.Services.Video;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using OpenCvSharp;
using Rectangle = System.Drawing.Rectangle;

namespace GI_Test
{
    [TestClass]
    public class TestCaptureRegressions
    {
        [TestMethod]
        public void ScaledDesktopCaptureMasksClippedHighDpiButtonsWithoutColorKey()
        {
            var capture = new Rectangle(-535, 201, 300, 90);
            var panel = new Rectangle(-1000, 195, 613, 276);
            var masks = new[]
            {
                panel,
                new Rectangle(-543, 200, 40, 41),
                new Rectangle(-498, 200, 40, 41),
                new Rectangle(-453, 200, 40, 41)
            };
            using (var image = new Bitmap(150, 45, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                var ink = Color.FromArgb(168, 171, 173);
                using (var graphics = Graphics.FromImage(image))
                    graphics.Clear(ink);

                MainWindow.FilterDesktopDebugOverlay(image, capture, masks, panel);

                // Half-size capture, first button clipped on the left, all three clipped on top.
                for (int y = 0; y < image.Height; y++)
                {
                    for (int x = 0; x < image.Width; x++)
                    {
                        bool button = y < 20 && (x < 16 || (x >= 18 && x < 39) || (x >= 41 && x < 61));
                        Assert.AreEqual((button ? Color.Black : ink).ToArgb(), image.GetPixel(x, y).ToArgb(),
                            $"Unexpected pixel at {x}, {y}");
                    }
                }
            }
        }

        [TestMethod]
        public void MinimizedDebugButtonsAreMaskedOnlyWhileVisible()
        {
            var capture = new Rectangle(800, 200, 300, 90);
            var restore = new Rectangle(820, 210, 63, 63);
            var settings = new Rectangle(890, 221, 40, 40);
            using (var image = new Bitmap(capture.Width, capture.Height))
            {
                using (var graphics = Graphics.FromImage(image))
                    graphics.Clear(Color.White);
                MainWindow.FilterDesktopDebugOverlay(image, capture, Array.Empty<Rectangle>(), Rectangle.Empty);
                Assert.AreEqual(Color.White.ToArgb(), image.GetPixel(50, 40).ToArgb());
                Assert.AreEqual(Color.White.ToArgb(), image.GetPixel(100, 40).ToArgb());

                MainWindow.FilterDesktopDebugOverlay(image, capture, new[] { restore, settings }, Rectangle.Empty);
                Assert.AreEqual(Color.Black.ToArgb(), image.GetPixel(50, 40).ToArgb());
                Assert.AreEqual(Color.Black.ToArgb(), image.GetPixel(100, 40).ToArgb());
                Assert.AreEqual(Color.White.ToArgb(), image.GetPixel(85, 40).ToArgb());
            }
        }

        [TestMethod]
        public void DebugTextStillFilteredAfterSlowFrameAndOnLargeScreens()
        {
            MainWindow.PreferFastDebugFilterIfSlow(Stopwatch.GetTimestamp() - Stopwatch.Frequency);
            foreach (int side in new[] { 120, 700 })
            {
                using (var image = new Bitmap(side, side))
                {
                    var panel = new Rectangle(0, 0, side - 1, side - 1);
                    var button = new Rectangle(40, 10, 22, 22);
                    var key = Color.FromArgb(159, 214, 165);
                    image.SetPixel(20, 20, key);
                    image.SetPixel(50, 20, Color.FromArgb(180, 160, 162, 164));
                    image.SetPixel(62, 20, Color.White);
                    image.SetPixel(side - 1, 20, key);
                    MainWindow.FilterDebugOverlayPixels(image, new List<Rectangle> { panel, button },
                        new List<Rectangle> { button }, panel, 1);
                    Assert.AreEqual(Color.Black.ToArgb(), image.GetPixel(20, 20).ToArgb());
                    Assert.AreEqual(Color.Black.ToArgb(), image.GetPixel(50, 20).ToArgb());
                    Assert.AreEqual(Color.White.ToArgb(), image.GetPixel(62, 20).ToArgb());
                    Assert.AreEqual(key.ToArgb(), image.GetPixel(side - 1, 20).ToArgb());
                }
            }
        }

        [TestMethod]
        public void FailedOptionOcrBacksOffAndRecoversWithoutBlockingChangedText()
        {
            using (var frame = new Mat(80, 200, MatType.CV_8UC1, Scalar.Black))
            {
                var screen = new Rectangle(0, 0, 1920, 1080);
                var crop = new Rect(1000, 90, 200, 80);
                var markers = new List<int> { 130 };
                var snapshot = new DialogueOptionSnapshot(frame, screen, crop, markers, 1);
                var now = DateTime.UtcNow;
                snapshot.RecordResult(false, now);
                Assert.IsTrue(snapshot.RetryDue(now.AddMilliseconds(400)));
                snapshot.RecordResult(false, now.AddMilliseconds(400));
                Assert.IsFalse(snapshot.RetryDue(now.AddMilliseconds(800)));
                Assert.IsTrue(snapshot.RetryDue(now.AddMilliseconds(1200)));
                Cv2.Rectangle(frame, new Rect(5, 32, 20, 10), Scalar.White, -1);
                Assert.IsNotNull(snapshot.ChangeReason(frame, screen, crop, markers));
                snapshot.RecordResult(true, now.AddMilliseconds(1200));
                Assert.IsFalse(snapshot.RetryDue(now.AddMinutes(1)));
            }
        }

        [TestMethod]
        public void RejectStaleAndOutOfBoundsVideoRegions()
        {
            var size = new System.Drawing.Size(320, 180);
            var region = new RegionInfo { VideoWidth = 320, VideoHeight = 180, X = 10, Y = 20, Width = 310, Height = 160 };
            Assert.AreEqual(new Rectangle(10, 20, 310, 160), Video.ValidateRegion(region, size));
            region.Width = int.MaxValue;
            Assert.ThrowsExactly<InvalidDataException>(() => Video.ValidateRegion(region, size));
            region.Width = 100;
            region.VideoHeight = 200;
            Assert.ThrowsExactly<InvalidDataException>(() => Video.ValidateRegion(region, size));
        }

        [STATestMethod]
        public void VideoSwitchUsesNewDecoderAndClearsSelectionAndSubtitles()
        {
            string prefix = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string first = prefix + ".avi", second = prefix + "-2.avi", json = prefix + "_region.json";
            var window = new Video(null);
            try
            {
                WriteVideo(first, 320, 180);
                WriteVideo(second, 240, 160);
                File.WriteAllText(json, JsonConvert.SerializeObject(new RegionInfo
                {
                    VideoPath = first, VideoWidth = 320, VideoHeight = 180,
                    X = 20, Y = 90, Width = 260, Height = 60, TimeCode = "00:00"
                }));
                window.OpenVideo(first);
                Assert.AreEqual(new Rectangle(20, 90, 260, 60), window.SelectedRegion);
                Assert.IsTrue(window.ProcessVideo.IsEnabled);
                var content = (System.Windows.FrameworkElement)window.Content;
                foreach (double width in new[] { 1250d, 1640d })
                {
                    content.Measure(new System.Windows.Size(width, 820));
                    content.Arrange(new System.Windows.Rect(0, 0, width, 820));
                    content.UpdateLayout();
                    Assert.AreEqual(window.SelectedRegion, window.GetSelectedRegionInVideoSpace());
                }
                window.Subtitles.Add(new SubtitleItem());
                window.SeekPreview(1);
                var end = (BitmapSource)window.PreviewImage.Source;
                var pixel = new byte[4];
                end.CopyPixels(new System.Windows.Int32Rect(5, 5, 1, 1), pixel, 4, 0);
                Assert.IsTrue(pixel[0] > 180, "Seek to duration should display the final frame.");
                window.OpenVideo(second);
                Assert.AreEqual(240, ((BitmapSource)window.PreviewImage.Source).PixelWidth);
                Assert.AreEqual(0, window.Subtitles.Count);
                Assert.IsTrue(window.SelectedRegion.IsEmpty);
                Assert.IsFalse(window.ProcessVideo.IsEnabled);
                window.SeekPreview(0);
                Assert.AreEqual(160, ((BitmapSource)window.PreviewImage.Source).PixelHeight);
            }
            finally
            {
                window.Close();
                File.Delete(first);
                File.Delete(second);
                File.Delete(json);
            }
        }

        [TestMethod]
        public void VariableRateClockReturnsToRealTimeAfterRepeatedTimestamps()
        {
            var clock = new VideoProcessor.SampleClock(24, 5);
            double previous = 0;
            int samples = 0;
            for (int frame = 0; frame <= 59 * 60; frame++)
            {
                double real = 1 + frame / 60.0;
                // The average frame interval exceeds two actual frame intervals.
                double pts = frame == 1 || frame == 3 ? real - 1.0 / 60 : real;
                if (clock.Advance(pts, out double time)) samples++;
                Assert.IsTrue(time >= previous);
                if (frame >= 5) Assert.AreEqual(real, time, 1e-6);
                previous = time;
            }
            Assert.AreEqual(60, previous, 1e-6);
            Assert.AreEqual(296, samples);

            clock = new VideoProcessor.SampleClock(24, 5);
            for (int frame = 0; frame < 240; frame++)
            {
                clock.Advance(0, out double time);
                Assert.AreEqual(frame / 24.0, time, 1e-6);
            }
        }

        [TestMethod]
        public void CancelDuringOcrLeavesExistingTracksAndRetryExtractsLastFrame()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".avi");
            string first = path + ".srt", second = path + ".official.srt";
            try
            {
                WriteVideo(path, 320, 180);
                File.WriteAllText(first, "previous");
                File.WriteAllText(second, "previous translation");
                using (var token = new System.Threading.CancellationTokenSource())
                using (var processor = new VideoProcessor(path, new Rectangle(0, 0, 320, 180), 10, 1))
                {
                    Assert.ThrowsExactly<OperationCanceledException>(() => processor.Extract(
                        frame => { token.Cancel(); return "cancelled"; }, first, officialPath: second, cancellation: token.Token));
                    Assert.AreEqual("previous", File.ReadAllText(first));
                    Assert.AreEqual("previous translation", File.ReadAllText(second));
                    var entries = processor.Extract(frame => "Last frame", first, officialPath: second);
                    Assert.AreEqual(1, entries.Count);
                    StringAssert.Contains(File.ReadAllText(first), "00:00:00,900 --> 00:00:01,000");
                    StringAssert.Contains(File.ReadAllText(first), "Last frame");
                    Assert.AreEqual("previous translation", File.ReadAllText(second));
                }
            }
            finally
            {
                File.Delete(path);
                File.Delete(first);
                File.Delete(second);
            }
        }

        // Signal the exact end of each track's enumeration, independent of disk
        // speed and FileSystemWatcher notification timing.
        private sealed class ObservedEntries : IReadOnlyCollection<SrtEntry>
        {
            public Action TrackWritten { get; set; }
            public int Count => 1;
            public IEnumerator<SrtEntry> GetEnumerator()
            {
                yield return new SrtEntry { Text = "new original", OfficialText = "new official" };
                TrackWritten();
            }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(2)]
        public void CancelWhileStagingEitherTrackKeepsPreviousFiles(int cancelAfter)
        {
            string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
            string first = Path.Combine(folder, "original.srt"), second = Path.Combine(folder, "official.srt");
            try
            {
                File.WriteAllText(first, "old original");
                File.WriteAllText(second, "old official");
                using (var source = new CancellationTokenSource())
                {
                    var entries = new ObservedEntries
                    {
                        TrackWritten = () =>
                        {
                            if (Directory.GetFiles(folder, "*.tmp").Length == cancelAfter) source.Cancel();
                        }
                    };
                    Assert.ThrowsExactly<OperationCanceledException>(() =>
                        VideoProcessor.WriteTracks(first, second, entries, source.Token));
                }
                Assert.AreEqual("old original", File.ReadAllText(first));
                Assert.AreEqual("old official", File.ReadAllText(second));
                Assert.AreEqual(2, Directory.GetFiles(folder).Length);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [TestMethod]
        public void EmptyScanLeavesBothTracksUntouchedAndDoesNotPublishBlankFiles()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".avi");
            string first = path + ".srt", second = path + ".official.srt";
            try
            {
                WriteVideo(path, 320, 180);
                File.WriteAllText(first, "previous");
                File.WriteAllText(second, "previous translation");
                using (var processor = new VideoProcessor(path, new Rectangle(0, 0, 320, 180), 10, 1))
                {
                    var entries = processor.Extract(frame => "  ", first, officialPath: second);
                    Assert.IsTrue(processor.Attempts > 0);
                    Assert.AreEqual(0, entries.Count);
                    Assert.AreEqual("previous", File.ReadAllText(first));
                    Assert.AreEqual("previous translation", File.ReadAllText(second));
                    File.Delete(first);
                    File.Delete(second);
                    VideoProcessor.WriteTracks(first, second, entries);
                    Assert.IsFalse(File.Exists(first));
                    Assert.IsFalse(File.Exists(second));
                    entries.Add(new SrtEntry { Text = "Original", OfficialText = "  " });
                    VideoProcessor.WriteTracks(first, second, entries);
                    StringAssert.Contains(File.ReadAllText(first), "Original");
                    Assert.IsFalse(File.Exists(second));
                }
            }
            finally
            {
                File.Delete(path);
                File.Delete(first);
                File.Delete(second);
            }
        }

        [TestMethod]
        [DataRow(180, 180)]
        [DataRow(255, 180)]
        [DataRow(180, 255)]
        [DataRow(255, 255)]
        public void DimRepliesUnderTheSameSpeakerReachOcrAsTwoFullFrames(int speaker, int body)
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".avi");
            string first = path + ".srt";
            try
            {
                using (var writer = new VideoWriter(path, VideoCaptureAPIs.OPENCV_MJPEG, FourCC.FromString("MJPG"),
                    10, new OpenCvSharp.Size(400, 100)))
                using (var frame = new Mat(100, 400, MatType.CV_8UC3, Scalar.Black))
                {
                    Assert.IsTrue(writer.IsOpened());
                    for (int i = 0; i < 40; i++)
                    {
                        frame.SetTo(Scalar.Black);
                        Cv2.PutText(frame, "Station attendant", new OpenCvSharp.Point(16, 30),
                            HersheyFonts.HersheySimplex, 0.9, Scalar.All(speaker), 2);
                        Cv2.PutText(frame, i < 20 ? "Yes" : "No!", new OpenCvSharp.Point(16, 82),
                            HersheyFonts.HersheySimplex, 1, Scalar.All(body), 2);
                        writer.Write(frame);
                    }
                }
                using (var processor = new VideoProcessor(path, new Rectangle(0, 0, 400, 100)))
                {
                    var entries = processor.Extract(frame =>
                    {
                        Assert.AreEqual(100, frame.Height);
                        Assert.AreEqual(400, frame.Width);
                        // Distinguish the two decoded images without a language model.
                        using (var letter = new Mat(frame, new Rect(16, 70, 8, 13)))
                            return Cv2.Mean(letter).Val0 < 20 ? "Station attendant\nYes" : "Station attendant\nNo!";
                    }, first);
                    Assert.AreEqual(2, entries.Count);
                    Assert.AreEqual(2, processor.Attempts);
                    Assert.AreEqual("Station attendant\nYes", entries[0].Text);
                    Assert.AreEqual("Station attendant\nNo!", entries[1].Text);
                    Assert.AreEqual(TimeSpan.FromSeconds(2), entries[0].EndTime);
                    Assert.AreEqual(entries[0].EndTime, entries[1].StartTime);
                    Assert.AreEqual(TimeSpan.FromSeconds(4), entries[1].EndTime);
                }
            }
            finally
            {
                File.Delete(path);
                File.Delete(first);
            }
        }

        [TestMethod]
        public void LockedOfficialTrackRestoresOriginalAndAllowsRetry()
        {
            string first = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".srt");
            string second = first + ".official.srt";
            try
            {
                File.WriteAllText(first, "old original");
                File.WriteAllText(second, "old official");
                var entries = new List<SrtEntry>
                {
                    new SrtEntry { StartTime = TimeSpan.FromHours(25), EndTime = TimeSpan.FromHours(26),
                        Text = "new original", OfficialText = "new official" }
                };
                using (File.Open(second, FileMode.Open, FileAccess.Read, FileShare.None))
                    Assert.Throws<IOException>(() => VideoProcessor.WriteTracks(first, second, entries));
                Assert.AreEqual("old original", File.ReadAllText(first));
                Assert.AreEqual("old official", File.ReadAllText(second));
                VideoProcessor.WriteTracks(first, second, entries);
                StringAssert.Contains(File.ReadAllText(first), "25:00:00,000 --> 26:00:00,000");
                StringAssert.Contains(File.ReadAllText(second), "new official");
            }
            finally
            {
                File.Delete(first);
                File.Delete(second);
            }
        }

        private static void WriteVideo(string path, int width, int height)
        {
            using (var writer = new VideoWriter(path, VideoCaptureAPIs.OPENCV_MJPEG, FourCC.FromString("MJPG"),
                10, new OpenCvSharp.Size(width, height)))
            {
                Assert.IsTrue(writer.IsOpened());
                for (int i = 0; i < 10; i++)
                    using (var frame = new Mat(height, width, MatType.CV_8UC3, Scalar.All(25 * i)))
                        writer.Write(frame);
            }
        }
    }
}
