using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace GI_Subtitles.Services.OCR
{
    /// <summary>Closed text buttons without a choice symbol, in client coordinates.</summary>
    internal static class PlainChoiceLocator
    {
        internal readonly struct Panel
        {
            internal readonly Rect Button;
            internal readonly Rect Text;
            internal readonly bool Standalone;

            internal Panel(Rect button, Rect text, bool standalone)
            {
                Button = button;
                Text = text;
                Standalone = standalone;
            }
        }

        internal static bool TryLocate(Mat frame, Point pointer, bool pressed, out Rect button, out Rect text)
        {
            button = text = default;
            if (frame == null || frame.Empty() || frame.Width < 320 || frame.Height < 180 ||
                pointer.X < 0 || pointer.X >= frame.Width || pointer.Y < 0 || pointer.Y >= frame.Height ||
                (frame.Type() != MatType.CV_8UC1 && frame.Type() != MatType.CV_8UC3 && frame.Type() != MatType.CV_8UC4))
                return false;

            using var gray = new Mat();
            if (frame.Channels() > 1) Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
            var panels = Detect(frame.Channels() == 1 ? frame : gray);
            foreach (var panel in panels)
            {
                if (!panel.Button.Contains(pointer)) continue;
                if (!pressed && !panel.Standalone && !panels.Exists(other => IsNeighbour(panel.Button, other.Button)))
                    continue;
                button = panel.Button;
                text = panel.Text;
                return true;
            }
            return false;
        }

        internal static List<Panel> Detect(Mat gray, Size? clientSize = null)
        {
            var panels = new List<Panel>();
            if (gray == null || gray.Empty() || gray.Type() != MatType.CV_8UC1) return panels;
            Size client = clientSize ?? gray.Size();
            if (client.Width < 320 || client.Height < 180) return panels;

            // Detect the complete panel grid once. Resizing only affects the outline
            // search. Lettering is checked in the original image.
            int side = Math.Min(client.Width, client.Height);
            int step = Math.Max(1, side / 480);
            using var edges = new Mat();
            if (step > 1)
                Cv2.Resize(gray, edges, new Size(gray.Width / step, gray.Height / step), 0, 0, InterpolationFlags.Area);
            else gray.CopyTo(edges);
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
            Cv2.MorphologyEx(edges, edges, MorphTypes.Gradient, kernel);
            Cv2.Threshold(edges, edges, 36, 255, ThresholdTypes.Binary);
            // A panel may run up to the edge of the game window.
            Cv2.Rectangle(edges, new Rect(0, 0, edges.Width, edges.Height), Scalar.White, 1);
            Cv2.FindContours(edges, out Point[][] contours, out _, RetrievalModes.List,
                ContourApproximationModes.ApproxSimple);

            var candidates = new List<Rect>();
            foreach (var contour in contours)
            {
                if (contour.Length < 4) continue;
                var r = Cv2.BoundingRect(contour);
                if (r.Height * step < Math.Max(12, side / 35) || r.Height * step > side / 9 ||
                    r.Width < r.Height * 4 || r.Width > r.Height * 20 || r.Width * step > client.Width * 0.7 ||
                    Cv2.ContourArea(contour) < (r.Width - 1) * (r.Height - 1) * 0.88) continue;
                candidates.Add(Rect.FromLTRB(r.Left * gray.Width / edges.Width, r.Top * gray.Height / edges.Height,
                    r.Right * gray.Width / edges.Width, r.Bottom * gray.Height / edges.Height));
            }

            // A tall connected stroke can split a bar's inner contour into pieces.
            // Resolve the whole enclosing outline before its nested fragments.
            candidates.Sort((a, b) => b.Width.CompareTo(a.Width));
            foreach (var box in candidates)
            {
                if (panels.Exists(p => Math.Abs(p.Button.Top - box.Top) <= box.Height / 4 &&
                    Math.Abs(p.Button.Bottom - box.Bottom) <= box.Height / 4 &&
                    p.Button.Left <= box.Left && p.Button.Right >= box.Right)) continue;
                if (HasText(gray, box, out var crop, out bool standalone))
                    panels.Add(new Panel(box, crop, standalone));
            }
            panels.Sort((a, b) => a.Button.Top.CompareTo(b.Button.Top));
            return panels;
        }

        internal static bool IsNeighbour(Rect row, Rect other)
        {
            int h = row.Height;
            int gap = Math.Max(row.Top - other.Bottom, other.Top - row.Bottom);
            return gap >= -h / 10 && gap <= h && Math.Abs(row.Height - other.Height) <= h / 4 &&
                Math.Abs(row.Left - other.Left) <= h / 2 && Math.Abs(row.Right - other.Right) <= h / 2;
        }

        private static bool HasText(Mat gray, Rect panel, out Rect crop, out bool standalone)
        {
            int h = panel.Height;
            int pad = Math.Max(2, h / 9);
            using var region = new Mat(gray, panel);
            using var ink = new Mat();
            Cv2.Canny(region, ink, 100, 210);
            using var interior = new Mat(ink, Rect.FromLTRB(pad, pad, panel.Width - pad, h - pad));
            Cv2.FindContours(interior, out Point[][] contours, out _, RetrievalModes.External,
                ContourApproximationModes.ApproxSimple);

            // Require multiple letter-sized strokes along a common text band.
            // A lone HUD symbol or the fill of a progress bar is insufficient.
            int count = 0, left = interior.Width, right = 0;
            foreach (var contour in contours)
            {
                Rect glyph = Cv2.BoundingRect(contour);
                if (glyph.Height < h * 0.18 || glyph.Height > h * 0.75 ||
                    glyph.Width < 2 || glyph.Width > h * 0.8 ||
                    Math.Abs(glyph.Top + glyph.Bottom - interior.Height) > h * 0.4) continue;
                left = Math.Min(left, glyph.Left);
                right = Math.Max(right, glyph.Right);
                count++;
            }
            // A single panel with a clear run of lettering works immediately.
            // Shorter labels require a click, a neighbour or previous observations.
            standalone = count >= 3 && right - left >= h;
            crop = default;
            if (count < 2 || right - left < h * 0.65) return false;

            // The interior is just evidence, never the OCR crop. Keep the full
            // width (including punctuation) and expand past strokes at either rim.
            int top = pad, bottom = h - pad;
            using var band = ink.ColRange(h / 2, panel.Width - h / 2);
            while (top > 0 && HasEdges(band, top)) top--;
            while (bottom < h && HasEdges(band, bottom - 1)) bottom++;
            crop = Rect.FromLTRB(panel.Left, panel.Top + top, panel.Right, panel.Top + bottom);
            return true;
        }

        private static bool HasEdges(Mat band, int y)
        {
            using var row = band.Row(y);
            return Cv2.CountNonZero(row) > 0;
        }
    }
}
