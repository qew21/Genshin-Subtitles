using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenCvSharp;
using Rectangle = System.Drawing.Rectangle;

namespace GI_Subtitles.Services.OCR
{
    // The OCR crop extends up to the top of the scene to include choices without
    // ellipses. Compare just the marker rows and previously recognized text lines.
    internal sealed class DialogueOptionSnapshot
    {
        private readonly Rectangle _screen;
        private readonly Rect _crop;
        private readonly int[] _markers;
        private readonly List<(Rect Band, byte[] Pixels)> _bands = new List<(Rect, byte[])>();

        internal DialogueOptionSnapshot(Mat frame, Rectangle screen, Rect crop, List<int> markers, double scale)
        {
            _screen = screen;
            _crop = crop;
            _markers = markers.ToArray();
            int radius = Math.Max(6, (int)Math.Round(14 * scale));
            foreach (int y in markers)
                AddTextLine(frame, y - crop.Y - radius, y - crop.Y + radius);
        }

        private int _failures;
        private DateTime _retryAt;

        // Empty OCR results can be transient. Retry promptly once, then back off
        // for unchanged pixels only. A real change creates a new snapshot immediately.
        internal void RecordResult(bool recognized, DateTime now)
        {
            _failures = recognized ? 0 : Math.Min(_failures + 1, 4);
            if (_failures > 0) _retryAt = now.AddMilliseconds(400 * (1 << (_failures - 1)));
        }

        internal bool RetryDue(DateTime now) => _failures > 0 && now >= _retryAt;

        internal void AddTextLine(Mat frame, int top, int bottom)
        {
            top = Math.Max(0, top);
            bottom = Math.Min(frame.Height, bottom);
            if (bottom <= top) return;
            foreach (var existing in _bands)
                if (existing.Band.Top <= top && existing.Band.Bottom >= bottom) return;
            var band = new Rect(0, top, frame.Width, bottom - top);
            _bands.Add((band, ReadBand(frame, band)));
        }

        internal string ChangeReason(Mat frame, Rectangle screen, Rect crop, List<int> markers)
        {
            if (screen != _screen) return "screen";
            if (crop != _crop) return "crop";
            if (markers.Count != _markers.Length) return "marker-count";
            for (int i = 0; i < markers.Count; i++)
                if (Math.Abs(markers[i] - _markers[i]) > 1) return "marker-position";

            foreach (var (band, prior) in _bands)
            {
                byte[] current = ReadBand(frame, band);
                // Compare against the original OCR frame, so gradual changes accumulate.
                // Ignore dim scenery and tiny fluctuations near the white-text threshold.
                int changed = 0;
                for (int i = 0; i < current.Length; i++)
                {
                    if ((current[i] >= 200) != (prior[i] >= 200) &&
                        Math.Abs(current[i] - prior[i]) >= 32 && ++changed >= 12)
                        return $"text-row-{band.Top}";
                }
            }
            return null;
        }

        private static byte[] ReadBand(Mat frame, Rect band)
        {
            using var line = new Mat(frame, band);
            using var gray = new Mat();
            if (line.Channels() == 1) line.CopyTo(gray);
            else Cv2.CvtColor(line, gray, ColorConversionCodes.BGR2GRAY);
            var pixels = new byte[band.Width * band.Height];
            Marshal.Copy(gray.Data, pixels, 0, pixels.Length);
            return pixels;
        }
    }
}
