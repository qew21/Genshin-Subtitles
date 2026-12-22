using System;
using System.Buffers;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace GI_Subtitles.Services.OCR
{
    /// <summary>Locate one choice in the pre-click frame, in frame coordinates.</summary>
    internal static class DialogueButtonLocator
    {
        internal static bool TryLocate(Mat frame, Point pointer, out Rect button, out Rect text)
        {
            button = text = default;
            if (frame == null || frame.Empty() || frame.Width < 320 || frame.Height < 180 ||
                pointer.X < frame.Width * 0.4 || pointer.X >= frame.Width ||
                pointer.Y < frame.Height * 0.08 || pointer.Y >= frame.Height * 0.94)
                return false;

            // Only inspect the pointer's horizontal strip. The icon can be far to
            // the left of the cursor when the user clicks a button's empty tail.
            int unit = Math.Max(6, (int)Math.Round(Math.Min(frame.Height, frame.Width * 0.7) / 32));
            var strip = Rect.FromLTRB(frame.Width * 2 / 5, Math.Max(0, pointer.Y - unit * 4),
                frame.Width, Math.Min(frame.Height, pointer.Y + unit * 4 + 1));
            using var source = new Mat(frame, strip);
            using var gray = new Mat();
            if (frame.Type() == MatType.CV_8UC1) source.CopyTo(gray);
            else if (frame.Type() == MatType.CV_8UC3 || frame.Type() == MatType.CV_8UC4)
                Cv2.CvtColor(source, gray, ColorConversionCodes.BGR2GRAY);
            else return false;

            var cursor = new Point(pointer.X - strip.X, pointer.Y - strip.Y);
            int count = gray.Width * gray.Height;
            byte[] pixels = ArrayPool<byte>.Shared.Rent(count);
            try
            {
                Marshal.Copy(gray.Data, pixels, 0, count);
                return LocateInStrip(gray, pixels, strip, cursor, unit, out button, out text);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(pixels);
            }
        }

        private static bool LocateInStrip(Mat gray, byte[] pixels, Rect strip, Point cursor, int unit,
            out Rect button, out Rect text)
        {
            button = text = default;
            using var mask = new Mat();
            double best = 0;
            // Join the disconnected strokes of map and quest symbols before
            // measuring them. Gold disks are dimmer than the white speech bubble.
            int kernel = Math.Max(1, unit / 16) * 2 + 1;
            using var seal = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(kernel, kernel));
            foreach (var (level, light) in new[] { (165, true), (85, true), (100, false) })
            {
                Cv2.Threshold(gray, mask, level, 255,
                    light ? ThresholdTypes.Binary : ThresholdTypes.BinaryInv);
                Cv2.MorphologyEx(mask, mask, MorphTypes.Close, seal);
                Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.List,
                    ContourApproximationModes.ApproxSimple);
                foreach (var contour in contours)
                {
                    Rect icon = Cv2.BoundingRect(contour);
                    int size = Math.Max(icon.Width, icon.Height);
                    int cx = icon.X + icon.Width / 2, cy = icon.Y + icon.Height / 2;
                    if (size < unit * 0.55 || size > unit * 1.85 ||
                        Math.Min(icon.Width, icon.Height) < size * 0.55 ||
                        Math.Abs(cy - cursor.Y) > size * 1.45 || cx > cursor.X + size * 1.45 ||
                        cx + size * 24 < cursor.X || cx + strip.X < strip.Right * 0.48 ||
                        Cv2.ContourArea(contour) < size * size * 0.20)
                        continue;

                    int stride = gray.Width;
                    int end = Math.Min(stride, cx + 6 * size);
                    if (end - cx < 3 * size) continue;
                    int step = Math.Max(1, size / 22);
                    int range = Math.Max(2, size / 5);
                    // The icon has padding on both sides; a glyph in a caption
                    // will usually have adjacent glyphs in one of these strips.
                    if (icon.Left < range || icon.Right + range >= stride) continue;
                    int clear = 0;
                    for (int y = icon.Top; y < icon.Bottom; y++)
                    {
                        int a = pixels[y * stride + icon.Left - range];
                        int b = pixels[y * stride + icon.Right + range];
                        if (light ? Math.Max(a, b) < 145 : Math.Min(a, b) > 140) clear++;
                    }
                    if (clear < icon.Height * 0.9) continue;
                    int top = FindEdge(pixels, stride, gray.Height, cx, end, cy, -1, size, step, out double upper);
                    int bottom = FindEdge(pixels, stride, gray.Height, cx, end, cy, 1, size, step, out double lower);
                    bool weakEdges = upper < 0.50 || lower < 0.50 ||
                        Math.Abs(top + bottom - cy * 2) > range + step;
                    if (weakEdges)
                    {
                        // When the panel blends into the scenery, require a rounded,
                        // filled speech bubble around the dots and a nearby text run.
                        if (level != 165 || Math.Abs(cursor.Y - cy) > size * 0.9) continue;
                        double fill = Cv2.ContourArea(contour) / ((icon.Width - 1) * (icon.Height - 1));
                        if (fill < 0.50 || fill > 0.92 || !DialogueOptionDetector.HasBubbleDots(gray, icon)) continue;
                        int half = (int)Math.Round(0.90 * size);
                        top = Math.Max(0, cy - half);
                        bottom = Math.Min(gray.Height, cy + half);
                    }
                    else
                    {
                        top = Math.Max(0, top - step * 2);
                        bottom = Math.Min(gray.Height, bottom + step * 2);
                    }
                    if (cursor.Y < top || cursor.Y >= bottom) continue;

                    int height = bottom - top;
                    int left = Math.Max(0, cx - height / 2);
                    int right = Math.Min(stride, cx + 10 * height);
                    int start = icon.Right + step * 2;
                    if (cursor.X < left || cursor.X >= right || start >= right) continue;
                    // Reject ordinary subtitle lines and other icons without a
                    // contrasting text run next to the symbol inside the same bar.
                    int strokes = 0, letterRows = 0;
                    for (int y = top + step * 2; y < bottom - 2 * step; y += step)
                    {
                        int brightEdges = 0;
                        for (int x = start + step; x < end; x += step)
                        {
                            int i = y * stride + x;
                            if (Math.Abs(pixels[i] - pixels[i - step]) < 55) continue;
                            strokes++;
                            if (Math.Max(pixels[i], pixels[i - step]) >= 170) brightEdges++;
                        }
                        if (brightEdges >= 2) letterRows++;
                    }
                    if (weakEdges && letterRows < size / (step * 4)) continue;
                    double score = weakEdges ? 1.8 : upper + lower -
                        Math.Abs(top + bottom - cy * 2) / (double)size + size / (double)unit * 0.25;
                    if (strokes < size / step || score <= best) continue;
                    right = FindTail(pixels, stride, cx + 3 * height, right, top, bottom, step);
                    if (cursor.X >= right) continue;
                    best = score;
                    button = Rect.FromLTRB(strip.X + left, strip.Y + top, strip.X + right, strip.Y + bottom);
                    text = Rect.FromLTRB(strip.X + start, button.Top + step, button.Right, button.Bottom - step);
                }
            }
            return best > 0;
        }

        private static int FindTail(byte[] pixels, int width, int start, int end, int top, int bottom, int step)
        {
            // A transparent fade has no hard stop. A solid shorter panel does,
            // so do not accept a click beyond its trailing edge.
            for (int x = start; x < end - step; x++)
            {
                int rising = 0, falling = 0;
                for (int y = top + 3 * step; y < bottom - 3 * step; y += step)
                {
                    int delta = pixels[y * width + x + step] - pixels[y * width + x - step];
                    if (delta > 30) rising++;
                    if (delta < -30) falling++;
                }
                if (Math.Max(rising, falling) * step >= (bottom - top - 6 * step) * 0.9)
                    return x + step;
            }
            return end;
        }

        private static int FindEdge(byte[] pixels, int width, int height, int left, int right, int center,
            int direction, int size, int step, out double support)
        {
            // Long horizontal transitions on both sides of the icon distinguish
            // the button from text baselines, even on a translucent background.
            int edge = center;
            support = 0;
            for (int offset = size * 2 / 3; offset <= size * 3 / 2; offset++)
            {
                int y = center + direction * offset;
                if (y < step || y + step >= height) break;
                int rising = 0, falling = 0;
                for (int x = left; x < right; x += step)
                {
                    int delta = pixels[(y + step) * width + x] - pixels[(y - step) * width + x];
                    if (delta > 10) rising++;
                    if (delta < -10) falling++;
                }
                double score = Math.Max(rising, falling) * step / (double)(right - left)
                    - Math.Abs(offset / (double)size - 0.9) * 0.45;
                if (score <= support) continue;
                support = score;
                edge = y;
            }
            return edge;
        }
    }
}
