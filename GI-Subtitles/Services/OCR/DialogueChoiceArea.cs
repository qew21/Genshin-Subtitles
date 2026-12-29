using System;
using System.Collections.Generic;
using GI_Subtitles.Core.Overlay;
using OpenCvSharp;
using Rectangle = System.Drawing.Rectangle;
using ScreenPoint = System.Drawing.Point;

namespace GI_Subtitles.Services.OCR
{
    /// <summary>Screen rectangles are physical pixels. Tracker points are relative to the scaled crop.</summary>
    internal readonly struct DialogueChoiceArea
    {
        private const int AnalysisMaxSide = 1920;
        private readonly DialogueButtonLocator.FrameCache _cache;
        internal bool LayoutReused => _cache.Reused;
        internal Rectangle Client { get; }
        internal Rectangle Active { get; }
        internal Rectangle Capture { get; }
        internal Size ClientSize { get; }
        internal Size FrameSize { get; }
        internal int MaxSide { get; }

        internal DialogueChoiceArea(Rectangle client)
        {
            if (client.Width <= 0 || client.Height <= 0) throw new ArgumentOutOfRangeException(nameof(client));
            _cache = new DialogueButtonLocator.FrameCache();
            Client = client;
            int left = (int)Math.Ceiling(client.Width * 0.45);
            int top = (int)Math.Ceiling(client.Height * 0.15);
            Active = Rectangle.FromLTRB(client.Left + left, client.Top + top, client.Right,
                client.Top + (int)Math.Ceiling(client.Height * 0.85));

            // Keep one row of context for outlines, badges and continuous strokes.
            // Align the crop to the original sampling grid, particularly at 2:1.
            double scale = Math.Min(1, AnalysisMaxSide / (double)Math.Max(client.Width, client.Height));
            int pad = (int)Math.Ceiling(Math.Min(client.Width, client.Height) / 16.0);
            int Inset(int edge) => Math.Max(0, (int)Math.Round(Math.Floor((edge - pad) * scale) / scale));
            int x = Inset(left), y = Inset(top);
            Capture = Rectangle.FromLTRB(client.Left + x, client.Top + y, client.Right, client.Bottom - y);
            ClientSize = ScaledSize(client, scale);
            int side = Math.Max(Capture.Width, Capture.Height);
            MaxSide = Math.Max(1, (int)Math.Round(side * scale));
            FrameSize = ScaledSize(Capture, MaxSide / (double)side);
        }

        private static Size ScaledSize(Rectangle bounds, double scale) => new Size(
            Math.Max(1, (int)Math.Round(bounds.Width * scale)), Math.Max(1, (int)Math.Round(bounds.Height * scale)));

        internal Point Pointer(ScreenPoint position, IReadOnlyList<RegionPair> pairs)
        {
            if (!Active.Contains(position)) return new Point(-1, -1);
            int count = Math.Min(pairs.Count, LiveOverlaySession.EnginePairCap);
            for (int i = 0; i < count; i++)
            {
                var box = pairs[i].Capture;
                if (!box.IsValid) continue;
                var subtitle = Rectangle.Intersect(Client, new Rectangle(box.X, box.Y, box.Width, box.Height));
                // Broad custom recognition regions may include the entire menu.
                if (subtitle.Height <= Client.Height / 3 && subtitle.Contains(position))
                    return new Point(-1, -1);
            }
            return new Point((position.X - Capture.X) * FrameSize.Width / Capture.Width,
                (position.Y - Capture.Y) * FrameSize.Height / Capture.Height);
        }

        // Learned rectangles stay relative to the full client across upgrades.
        internal Rect ToClient(Rect local) => new Rect(
            local.X + ClientSize.Width - FrameSize.Width,
            local.Y + (ClientSize.Height - FrameSize.Height) / 2, local.Width, local.Height);

        internal DialogueButtonLocator.Layout Detect(Mat frame)
        {
            if (frame.Size() != FrameSize)
                throw new ArgumentException($"Expected a {FrameSize} dialogue crop, received {frame.Size()}.", nameof(frame));
            return DialogueButtonLocator.Detect(frame, ClientSize, _cache);
        }
    }
}
