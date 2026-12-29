using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace GI_Subtitles.Services.OCR
{
    /// <summary>Resolve all button geometry before hit-testing the pointer.</summary>
    internal static class DialogueButtonLocator
    {
        internal sealed class Row
        {
            internal Rect Body, Badge, Text;
            internal bool Paired, Standalone;
            internal bool Contains(Point p) => Body.Contains(p) || (Badge.Width > 0 && Badge.Contains(p));
        }

        internal sealed class Layout
        {
            internal static readonly Layout NoInk = new Layout(new List<Row>());
            private readonly List<Row> _rows;
            internal Layout(List<Row> rows) => _rows = rows;
            internal bool HasRows => _rows.Count != 0;
            internal Row HitTest(Point pointer) => _rows.Find(r => r.Contains(pointer));
        }

        // Owned by one capture area, which serializes its background work.
        // Only the detector's input is cached. Click tracking still receives
        // every fresh color frame with its original capture timestamps.
        internal sealed class FrameCache
        {
            private byte[] _pixels;
            private Size _size, _client;
            private Layout _layout;
            internal bool Reused { get; private set; }

            internal Layout Lookup(byte[] pixels, int count, Size size, Size client)
            {
                Reused = _layout != null && size == _size && client == _client &&
                    pixels.AsSpan(0, count).SequenceEqual(_pixels);
                return Reused ? _layout : null;
            }

            internal void Store(byte[] pixels, int count, Size size, Size client, Layout layout)
            {
                if (_pixels == null || _pixels.Length != count) _pixels = new byte[count];
                Buffer.BlockCopy(pixels, 0, _pixels, 0, count);
                _size = size;
                _client = client;
                _layout = layout;
            }
        }

        private sealed class Candidate
        {
            internal Rect Body, Badge, Icon, Text;
            internal bool Standalone, Paired;
            internal double Quality;
            internal int Center => Body.Y + Body.Height / 2;
            internal int Anchor => Icon.Width == 0 ? Body.Left : Icon.Left + Icon.Width / 2;
        }

        internal static bool TryLocate(Mat frame, Point pointer, out Rect button, out Rect text)
        {
            button = text = default;
            var row = Detect(frame).HitTest(pointer);
            if (row == null || !(row.Paired || row.Standalone)) return false;
            button = row.Badge.Contains(pointer) ? row.Badge : row.Body;
            text = row.Text;
            return true;
        }

        internal static Layout Detect(Mat frame, Size? clientSize = null, FrameCache cache = null)
        {
            if (frame == null || frame.Empty())
                return new Layout(new List<Row>());
            // Minimum size and symbol scale describe the window, not its crop.
            Size client = clientSize ?? frame.Size();
            if (client.Width < 320 || client.Height < 180)
                return new Layout(new List<Row>());
            using var gray = new Mat();
            if (frame.Type() == MatType.CV_8UC1) frame.CopyTo(gray);
            else if (frame.Type() == MatType.CV_8UC3 || frame.Type() == MatType.CV_8UC4)
                Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
            else return new Layout(new List<Row>());

            Size size = gray.Size();
            int count = size.Width * size.Height;
            byte[] pixels = ArrayPool<byte>.Shared.Rent(count);
            try
            {
                Marshal.Copy(gray.Data, pixels, 0, count);
                var previous = cache?.Lookup(pixels, count, size, client);
                if (previous != null) return previous;
                int unit = Math.Max(6, (int)Math.Round(Math.Min(client.Height, client.Width * 0.7) / 32));
                var result = HasPossibleInk(pixels, size, unit)
                    ? DetectRows(gray, pixels, client, unit)
                    : Layout.NoInk;
                cache?.Store(pixels, count, size, client, result);
                return result;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(pixels);
            }
        }

        // Two strokes, or a marker and a single glyph, produce four alternating
        // edges. Inspect the whole scanline: short labels can be widely spaced.
        // Compare over two pixels to retain antialiased edges. A single possible
        // line in either polarity warrants the full, uncropped layout search.
        private static bool HasPossibleInk(byte[] pixels, Size size, int unit)
        {
            int pitch = Math.Max(1, unit / 10);
            for (int y = 0; y < size.Height; y += pitch)
            {
                int offset = y * size.Width;
                int direction = 0, edges = 0;
                for (int x = 2; x < size.Width; x++)
                {
                    int delta = pixels[offset + x] - pixels[offset + x - 2];
                    if (delta > -36 && delta < 36) continue;
                    int sign = delta > 0 ? 1 : -1;
                    if (sign == direction) continue;
                    direction = sign;
                    if (++edges == 4) return true;
                }
            }
            return false;
        }

        private static Layout DetectRows(Mat gray, byte[] pixels, Size client, int unit)
        {
            var candidates = new List<Candidate>();
            FindSymbolRows(gray, pixels, unit, candidates);
            foreach (var panel in PlainChoiceLocator.Detect(gray, client))
            {
                candidates.Add(new Candidate
                {
                    Body = panel.Button, Text = panel.Text, Standalone = panel.Standalone
                });
            }
            return Resolve(candidates, pixels, gray.Width);
        }

        private static void FindSymbolRows(Mat gray, byte[] pixels, int unit, List<Candidate> candidates)
        {
            using var mask = new Mat();
            var symbols = new List<Rect>();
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
                        Cv2.ContourArea(contour) < size * size * 0.20)
                        continue;

                    int stride = gray.Width;
                    int end = Math.Min(stride, cx + 6 * size);
                    if (end - cx < 3 * size) continue;
                    // Keep the symbol even if this row's panel blends into the
                    // scene. A repeated column can supply its missing edges.
                    symbols.Add(icon);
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
                        if (level != 165) continue;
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
                    int height = bottom - top;
                    int left = Math.Max(0, cx - height / 2);
                    int right = Math.Min(stride, cx + 20 * height);
                    int start = icon.Right + step * 2;
                    if (height < 6 * step + 1 || start >= right) continue;
                    if (!HasTextRun(pixels, stride, start, end, top, bottom, size, step, weakEdges)) continue;
                    double score = weakEdges ? 1.8 : upper + lower -
                        Math.Abs(top + bottom - cy * 2) / (double)size + size / (double)unit * 0.25;
                    right = FindTail(pixels, stride, cx + 3 * height, right, top, bottom, step);
                    TryFindBadge(gray, cy, height, left, out var index);
                    // Two neighbouring subtitle baselines can mimic partial
                    // panel edges. An isolated icon needs a distinct marker or
                    // continuous support along both sides of its own panel.
                    bool standalone = weakEdges || index.Width > 0 ||
                        Math.Min(upper, lower) >= 2.0 / 3 ||
                        (level == 165 && DialogueOptionDetector.HasBubbleDots(gray, icon));
                    candidates.Add(new Candidate
                    {
                        Body = Rect.FromLTRB(left, top, right, bottom), Icon = icon, Badge = index,
                        Text = Rect.FromLTRB(start, top + step, right, bottom - step),
                        Quality = score, Standalone = standalone
                    });
                }
            }
            CompleteColumns(gray, pixels, candidates, symbols);
        }

        private static bool HasTextRun(byte[] pixels, int stride, int start, int end, int top, int bottom,
            int size, int step, bool weakEdges)
        {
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
            return strokes >= size / step && (!weakEdges || letterRows >= size / (step * 4));
        }

        private static bool RepeatedMarker(Rect original, Rect other) =>
            original.Width > 0 && other.Width > 0 &&
            Math.Abs(original.Width - other.Width) <= original.Width / 3 &&
            Math.Abs(original.Height - other.Height) <= original.Height / 3 &&
            Math.Abs(original.Left + original.Width / 2 - other.Left - other.Width / 2) <= original.Width / 3;

        private static bool NeighbourDistance(int distance, int height) =>
            distance >= height * 0.85 && distance <= height * 2.5;

        private static void CompleteColumns(Mat gray, byte[] pixels, List<Candidate> rows, List<Rect> symbols)
        {
            // Only measured rows can seed a column. Never extrapolate from
            // another inferred row or from a stored cursor location.
            int measured = rows.Count;
            for (int i = 0; i < measured; i++)
            {
                var seed = rows[i];
                if (!seed.Standalone) continue;
                int h = seed.Body.Height;
                foreach (var symbol in symbols)
                {
                    int cy = symbol.Y + symbol.Height / 2;
                    int dy = cy - (seed.Icon.Y + seed.Icon.Height / 2);
                    if (!NeighbourDistance(Math.Abs(dy), h) || !RepeatedMarker(seed.Icon, symbol)) continue;
                    int top = seed.Body.Top + dy, bottom = seed.Body.Bottom + dy;
                    if (top < 0 || bottom > gray.Height) continue;
                    if (rows.Exists(row => Math.Abs(row.Center - cy) < h / 2 && Aligned(seed, row))) continue;

                    int size = Math.Max(symbol.Width, symbol.Height);
                    int step = Math.Max(1, size / 22);
                    int start = symbol.Right + 2 * step;
                    int end = Math.Min(seed.Body.Right, seed.Anchor + 6 * size);
                    if (!HasTextRun(pixels, gray.Width, start, end, top, bottom, size, step, true)) continue;
                    TryFindBadge(gray, cy, h, seed.Body.Left, out var badge);
                    // If the layout has a second column of number badges, it
                    // must repeat too. This rules out an unrelated HUD icon.
                    if (seed.Badge.Width > 0 && !RepeatedMarker(seed.Badge, badge)) continue;
                    rows.Add(new Candidate
                    {
                        Body = Rect.FromLTRB(seed.Body.Left, top, seed.Body.Right, bottom),
                        Text = Rect.FromLTRB(start, top + step, seed.Body.Right, bottom - step),
                        Icon = symbol, Badge = badge
                    });
                }
            }
        }

        private static bool Aligned(Candidate a, Candidate b)
        {
            if (a.Icon.Width == 0 && b.Icon.Width == 0)
                return PlainChoiceLocator.IsNeighbour(a.Body, b.Body);
            int h = Math.Max(a.Body.Height, b.Body.Height);
            int distance = Math.Abs(a.Center - b.Center);
            return NeighbourDistance(distance, h) &&
                Math.Abs(a.Body.Height - b.Body.Height) <= h / 3 &&
                Math.Abs(a.Anchor - b.Anchor) <= h / 3 &&
                Math.Abs(a.Body.Right - b.Body.Right) <= Math.Max(h, a.Body.Width / 4);
        }

        private static bool SameRow(Candidate a, Candidate b)
        {
            int overlap = Math.Min(a.Body.Right, b.Body.Right) - Math.Max(a.Body.Left, b.Body.Left);
            return Math.Abs(a.Center - b.Center) < Math.Max(a.Body.Height, b.Body.Height) / 2 &&
                overlap > Math.Min(a.Body.Width, b.Body.Width) / 2;
        }

        private static Layout Resolve(List<Candidate> candidates, byte[] pixels, int width)
        {
            // One symbol may have several contours. A character further along
            // the same bar may also look like a symbol. Resolve these conflicts
            // for the whole column, independent of where the mouse lands.
            foreach (var c in candidates)
                c.Paired = candidates.Exists(other => Aligned(c, other));
            var unique = new List<Candidate>();
            foreach (var c in candidates.OrderByDescending(r => r.Paired)
                .ThenByDescending(r => r.Badge.Width > 0)
                .ThenBy(r => r.Icon.Width == 0 ? r.Body.Left + r.Body.Height : r.Anchor)
                .ThenByDescending(r => r.Quality))
            {
                if (c.Icon.Width > 0 && !c.Paired && !c.Standalone) continue;
                if (!unique.Exists(other => SameRow(c, other))) unique.Add(c);
            }

            var rows = new List<Row>();
            while (unique.Count != 0)
            {
                var group = new List<Candidate> { unique[0] };
                unique.RemoveAt(0);
                for (int i = 0; i < group.Count; i++)
                for (int j = unique.Count - 1; j >= 0; j--)
                {
                    if (!Aligned(group[i], unique[j])) continue;
                    group.Add(unique[j]);
                    unique.RemoveAt(j);
                }

                int column = TextColumn(group, pixels, width);
                foreach (var r in group)
                {
                    if (r.Icon.Width > 0 && group.Count == 1 && !r.Standalone) continue;
                    int end = r.Text.Right;
                    while (end < width && CrossesInk(pixels, width, r.Text, end)) end++;
                    int start = r.Icon.Width == 0 ? r.Text.Left : Math.Max(r.Icon.Right, column);
                    rows.Add(new Row
                    {
                        Body = Rect.FromLTRB(r.Body.Left, r.Body.Top, end, r.Body.Bottom), Badge = r.Badge,
                        Text = Rect.FromLTRB(start, r.Text.Top, end, r.Text.Bottom),
                        Paired = group.Count > 1, Standalone = r.Standalone
                    });
                }
            }
            return new Layout(rows);
        }

        private static int TextColumn(List<Candidate> group, byte[] pixels, int width)
        {
            // Start after the widest symbol. Don't skip a short first character
            // just because the proposed divider lands in the next word space.
            int column = group.Max(r => r.Text.Left);
            foreach (var r in group)
            {
                if (r.Icon.Width == 0) continue;
                for (int x = r.Text.Left; x < column; x++)
                {
                    if (InkColumn(pixels, width, r.Text, x)) column = x;
                }
            }
            // Moving the divider for one row can put it inside another glyph.
            while (group.Exists(r => r.Icon.Width > 0 && column > r.Icon.Right &&
                CrossesInk(pixels, width, r.Text, column))) column--;
            return column;
        }

        // Compare local contrast so light and inverted lettering behave alike.
        private static bool CrossesInk(byte[] pixels, int width, Rect row, int split) =>
            InkColumn(pixels, width, row, split - 1) && InkColumn(pixels, width, row, split);

        private static bool InkColumn(byte[] pixels, int width, Rect row, int x)
        {
            int inset = Math.Max(1, row.Height / 10);
            int darkest = 255, brightest = 0;
            for (int y = row.Top + inset; y < row.Bottom - inset; y++)
            {
                int value = pixels[y * width + x];
                darkest = Math.Min(darkest, value);
                brightest = Math.Max(brightest, value);
                if (brightest - darkest >= 55) return true;
            }
            return false;
        }

        private static bool TryFindBadge(Mat gray, int cy, int height, int left, out Rect index)
        {
            index = default;
            int x = Math.Max(0, left - height * 3 / 2);
            int y = Math.Max(0, cy - height / 2);
            if (left <= x) return false;
            using var roi = new Mat(gray, Rect.FromLTRB(x, y, left, Math.Min(gray.Height, cy + height / 2)));
            using var mask = new Mat();
            foreach (bool dark in new[] { true, false })
            {
                Cv2.Threshold(roi, mask, dark ? 45 : 210, 255, dark ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary);
                Cv2.FindContours(mask, out Point[][] shapes, out _, RetrievalModes.List, ContourApproximationModes.ApproxSimple);
                foreach (var shape in shapes)
                {
                    var box = Cv2.BoundingRect(shape);
                    if (box.Width < height * 0.35 || box.Width > height * 0.8 ||
                        Math.Abs(box.Width - box.Height) > height * 0.12 ||
                        Math.Abs(y + box.Y + box.Height / 2 - cy) > height * 0.14) continue;
                    double fill = Cv2.ContourArea(shape) / (box.Width * box.Height);
                    if (fill < 0.55 || fill > 0.91) continue;
                    index = new Rect(x + box.X, y + box.Y, box.Width, box.Height);
                    return true;
                }
            }
            return false;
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
