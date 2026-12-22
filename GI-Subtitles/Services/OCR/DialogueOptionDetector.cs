using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace GI_Subtitles.Services.OCR
{
    /// <summary>
    /// Finds aligned dark dots inside bright dialogue icons at their observed UI scale.
    /// </summary>
    internal static class DialogueOptionDetector
    {
        private const int ReferenceWidth = 1920;
        private const int ReferenceHeight = 1080;

        public static bool TryFindTextRegion(
            Mat screen,
            out Rect textRegion,
            out double confidence,
            double threshold = 0.74)
            => TryFindTextRegion(screen, out textRegion, out confidence, out _, threshold);

        internal static bool TryFindTextRegion(
            Mat screen, out Rect textRegion, out double confidence, out List<int> markerRows, double threshold)
        {
            markerRows = new List<int>();
            textRegion = default;
            confidence = 0;
            if (screen == null || screen.Empty() || screen.Width < 640 || screen.Height < 360)
            {
                return false;
            }

            double scale = Math.Min(1, Math.Min(ReferenceWidth / (double)screen.Width,
                ReferenceHeight / (double)screen.Height));
            using var resized = new Mat();
            if (scale < 1)
                Cv2.Resize(screen, resized, new Size(), scale, scale, InterpolationFlags.Area);
            Mat image = scale < 1 ? resized : screen;
            var search = Rect.FromLTRB(image.Width * 2 / 5, image.Height / 12,
                image.Width * 19 / 20, image.Height * 19 / 20);
            using var roi = new Mat(image, search);
            using var gray = new Mat();
            if (image.Channels() == 1) roi.CopyTo(gray);
            else Cv2.CvtColor(roi, gray, ColorConversionCodes.BGR2GRAY);

            var markers = FindMarkers(gray, search, image.Height < 720, threshold, out confidence);
            if (markers.Count == 0) return false;

            // Prefer a common icon column; merge duplicate observations across cuts.
            var rows = markers.OrderByDescending(m => m.Score)
                .GroupByColumnAndRow();
            var last = rows[rows.Count - 1];
            confidence = rows.Max(m => m.Score);
            foreach (var row in rows) markerRows.Add((int)Math.Round(row.Y / scale));
            int left = (int)Math.Floor((last.X + 2.35 * last.Pitch) / scale);
            int right = Math.Min(screen.Width, left + (int)Math.Ceiling(74 * last.Pitch / scale));
            int bottom = Math.Min(screen.Height, (int)Math.Ceiling((last.Y + 5 * last.Pitch) / scale));
            if (left >= right) return false;
            textRegion = Rect.FromLTRB(left, (int)(search.Y / scale), right, bottom);
            return true;
        }

        internal static bool HasBubbleDots(Mat gray, Rect icon)
        {
            // Inspect just the proposed icon, not the entire option column. The
            // dots must sit inside the bubble and span roughly half its width.
            if (icon.Width < 12 || icon.Height < icon.Width * 0.65 || icon.Height > icon.Width * 1.15)
                return false;
            using var crop = new Mat(gray, icon);
            return FindMarkers(crop, icon, icon.Width < 24, 0.74, out _).Any(marker =>
                Math.Abs(marker.X - CenterX(icon)) <= icon.Width * 0.12 &&
                Math.Abs(marker.Y - CenterY(icon)) <= icon.Height * 0.18 &&
                marker.Pitch >= icon.Width * 0.17 && marker.Pitch <= icon.Width * 0.33);
        }

        private static List<Marker> FindMarkers(Mat gray, Rect search, bool small,
            double threshold, out double confidence)
        {
            confidence = 0;
            var markers = new List<Marker>();
            // Small antialiased dots can touch at the normal cuts. A lower cut
            // separates their dark cores on low-resolution frames.
            // Score shape and local contrast independently of the desktop resolution.
            using var binary = new Mat();
            foreach (int level in small ? new[] { 135, 165, 210 } : new[] { 165, 210 })
            {
                Cv2.Threshold(gray, binary, level, 255, ThresholdTypes.BinaryInv);
                Cv2.FindContours(binary, out Point[][] contours, out _, RetrievalModes.List,
                    ContourApproximationModes.ApproxSimple);
                var dots = contours.Select(c => Cv2.BoundingRect(c))
                    .Where(r => r.Width >= 2 && r.Width <= 13 && r.Height >= 2 && r.Height <= 13 &&
                        Math.Max(r.Width, r.Height) <= 1.6 * Math.Min(r.Width, r.Height))
                    .OrderBy(r => r.X).ToArray();
                for (int i = 0; i < dots.Length; i++)
                {
                    Rect a = dots[i];
                    for (int j = i + 1; j < dots.Length && dots[j].X <= a.X + 23; j++)
                    {
                        Rect b = dots[j];
                        if (!Adjacent(a, b)) continue;
                        for (int k = j + 1; k < dots.Length && dots[k].X <= b.X + 23; k++)
                        {
                            Rect c = dots[k];
                            if (!Adjacent(b, c)) continue;
                            double pitch = (CenterX(c) - CenterX(a)) / 2.0;
                            double error = Math.Abs(CenterX(b) - CenterX(a) - pitch);
                            if (error > Math.Max(0.75, pitch * 0.12)) continue;
                            int y = (CenterY(a) + CenterY(b) + CenterY(c)) / 3;
                            int radius = Math.Max(2, (int)Math.Round(pitch * 0.46));
                            if (y < radius || y + radius >= gray.Height) continue;
                            int contrast = Math.Min(Contrast(gray, a, y, radius),
                                Math.Min(Contrast(gray, b, y, radius), Contrast(gray, c, y, radius)));
                            if (contrast < 38) continue;
                            double score = 0.8 + Math.Min(0.2, contrast / 650.0) - error / pitch * 0.5;
                            confidence = Math.Max(confidence, score);
                            if (score >= threshold)
                                markers.Add(new Marker(search.X + CenterX(b), search.Y + y, pitch, score));
                        }
                    }
                }
            }
            return markers;
        }

        private static int CenterX(Rect r) => r.X + r.Width / 2;
        private static int CenterY(Rect r) => r.Y + r.Height / 2;

        private static bool Adjacent(Rect a, Rect b)
        {
            int gap = CenterX(b) - CenterX(a);
            return gap >= 3 && gap <= 22 && Math.Abs(CenterY(a) - CenterY(b)) <= 1 &&
                Math.Abs(a.Width - b.Width) <= 2 && Math.Abs(a.Height - b.Height) <= 2 &&
                gap >= 1.3 * Math.Min(a.Width, b.Width) && gap <= 3.4 * Math.Min(a.Width, b.Width);
        }

        private static int Contrast(Mat gray, Rect dot, int y, int radius)
        {
            int x = CenterX(dot);
            int background = Math.Min(gray.At<byte>(y - radius, x), gray.At<byte>(y + radius, x));
            return background < 175 ? 0 : background - gray.At<byte>(CenterY(dot), x);
        }

        private readonly struct Marker
        {
            public readonly int X, Y;
            public readonly double Pitch, Score;
            public Marker(int x, int y, double pitch, double score)
            {
                X = x;
                Y = y;
                Pitch = pitch;
                Score = score;
            }
        }

        private static List<Marker> GroupByColumnAndRow(this IEnumerable<Marker> candidates)
        {
            var unique = new List<Marker>();
            foreach (var m in candidates)
                if (!unique.Any(u => Math.Abs(u.X - m.X) < m.Pitch && Math.Abs(u.Y - m.Y) < m.Pitch))
                    unique.Add(m);
            return unique.Select(a => unique.Where(b => Math.Abs(a.X - b.X) <= a.Pitch &&
                    Math.Abs(a.Pitch - b.Pitch) <= 0.3 * a.Pitch).ToList())
                .OrderByDescending(column => column.Count).First().OrderBy(m => m.Y).ToList();
        }
    }
}
