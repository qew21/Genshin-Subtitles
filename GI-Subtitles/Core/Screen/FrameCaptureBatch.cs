using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace GI_Subtitles.Core.Screen
{
    /// <summary>Worker-owned, single-tick snapshots. Returned crops belong to the caller.</summary>
    public sealed class FrameCaptureBatch : IDisposable
    {
        private sealed class Snapshot
        {
            public Rectangle Bounds;
            public Bitmap Image;
        }
        private readonly Func<Rectangle, Bitmap> _capture;
        private readonly Func<Rectangle, int, Bitmap> _captureScaled;
        private readonly List<Snapshot> _snapshots = new List<Snapshot>();
        private readonly List<Rectangle> _sharedGroups = new List<Rectangle>();
        private readonly Dictionary<(Rectangle Bounds, int MaxSide), ExceptionDispatchInfo> _failedSharedCaptures =
            new Dictionary<(Rectangle Bounds, int MaxSide), ExceptionDispatchInfo>();
        private readonly Action<Rectangle, Exception> _reportSharedFailure;
        private bool _disposed;
        public int PhysicalCaptures { get; private set; }
        public int ReusedRequests { get; private set; }
        public long CapturedPixels { get; private set; }
        public double CaptureMs { get; private set; }
        public int CaptureFailures { get; private set; }

        public FrameCaptureBatch(Func<Rectangle, Bitmap> capture, Func<Rectangle, int, Bitmap> captureScaled,
            IEnumerable<Rectangle> fullResolutionRegions, Action<Rectangle, Exception> reportSharedFailure = null)
        {
            _capture = capture ?? throw new ArgumentNullException(nameof(capture));
            _captureScaled = captureScaled ?? throw new ArgumentNullException(nameof(captureScaled));
            _reportSharedFailure = reportSharedFailure;
            var groups = new List<Tuple<Rectangle, int>>();
            foreach (Rectangle region in fullResolutionRegions)
            {
                Validate(region);
                Rectangle merged = region;
                int count = 1;
                for (int i = groups.Count - 1; i >= 0; i--)
                {
                    Rectangle union = Rectangle.Union(merged, groups[i].Item1);
                    if (Area(union) <= Area(merged) + Area(groups[i].Item1) && Area(union) <= 8_000_000)
                    {
                        merged = union; count += groups[i].Item2; groups.RemoveAt(i);
                    }
                }
                groups.Add(Tuple.Create(merged, count));
            }
            foreach (var group in groups) if (group.Item2 > 1) _sharedGroups.Add(group.Item1);
        }

        public void PrimeScaled(Rectangle bounds, int maxSide)
        {
            Check(); Validate(bounds);
            if (maxSide <= 0) throw new ArgumentOutOfRangeException(nameof(maxSide));
            Bitmap image = Acquire(bounds, maxSide);
            _snapshots.Add(new Snapshot { Bounds = bounds, Image = image });
        }

        public bool TryPrimeScaled(Rectangle bounds, int maxSide)
        {
            Check(); Validate(bounds);
            if (maxSide <= 0) throw new ArgumentOutOfRangeException(nameof(maxSide));
            var key = (bounds, EffectiveMaxSide(bounds, maxSide));
            if (_failedSharedCaptures.ContainsKey(key)) return false;

            try
            {
                PrimeScaled(bounds, maxSide);
                return true;
            }
            catch (Exception ex)
            {
                _failedSharedCaptures.Add(key, ExceptionDispatchInfo.Capture(ex));
                _reportSharedFailure?.Invoke(bounds, ex);
                return false;
            }
        }

        public Bitmap Capture(Rectangle bounds) => Read(bounds, Math.Max(bounds.Width, bounds.Height), true);
        public Bitmap CaptureScaled(Rectangle bounds, int maxSide) => Read(bounds, maxSide, false);

        private Bitmap Read(Rectangle bounds, int maxSide, bool fullResolution)
        {
            Check(); Validate(bounds);
            if (maxSide <= 0) throw new ArgumentOutOfRangeException(nameof(maxSide));
            double scale = Math.Min(1, maxSide / (double)Math.Max(bounds.Width, bounds.Height));
            int width = Math.Max(1, (int)Math.Round(bounds.Width * scale));
            int height = Math.Max(1, (int)Math.Round(bounds.Height * scale));
            foreach (Snapshot snapshot in _snapshots)
            {
                double sx = snapshot.Image.Width / (double)snapshot.Bounds.Width;
                double sy = snapshot.Image.Height / (double)snapshot.Bounds.Height;
                if (!snapshot.Bounds.Contains(bounds) || sx + 0.00001 < width / (double)bounds.Width ||
                    sy + 0.00001 < height / (double)bounds.Height) continue;
                int left = Math.Max(0, (int)Math.Floor((bounds.Left - snapshot.Bounds.Left) * sx));
                int top = Math.Max(0, (int)Math.Floor((bounds.Top - snapshot.Bounds.Top) * sy));
                int right = Math.Min(snapshot.Image.Width, (int)Math.Ceiling((bounds.Right - snapshot.Bounds.Left) * sx));
                int bottom = Math.Min(snapshot.Image.Height, (int)Math.Ceiling((bounds.Bottom - snapshot.Bounds.Top) * sy));
                Rectangle cropBounds = Rectangle.FromLTRB(left, top, right, bottom);
                ReusedRequests++;
                if (cropBounds.Width == width && cropBounds.Height == height)
                    return snapshot.Image.Clone(cropBounds, PixelFormat.Format24bppRgb);
                using (Bitmap crop = snapshot.Image.Clone(cropBounds, PixelFormat.Format24bppRgb))
                {
                    return new Bitmap(crop, width, height);
                }
            }
            if (fullResolution)
            {
                foreach (Rectangle group in _sharedGroups)
                    if (group.Contains(bounds) && TryPrimeScaled(group, Math.Max(group.Width, group.Height)))
                        return Read(bounds, maxSide, true);
            }
            if (_failedSharedCaptures.TryGetValue((bounds, EffectiveMaxSide(bounds, maxSide)), out var failure))
                failure.Throw();
            // A single small ROI goes straight to the backend: no full-screen staging or extra clone.
            return Acquire(bounds, fullResolution ? 0 : maxSide);
        }

        private static int EffectiveMaxSide(Rectangle bounds, int maxSide) =>
            Math.Min(Math.Max(bounds.Width, bounds.Height), maxSide);

        private Bitmap Acquire(Rectangle bounds, int maxSide)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                Bitmap image = maxSide == 0 ? _capture(bounds) : _captureScaled(bounds, maxSide);
                if (image == null) throw new InvalidOperationException("Capture backend returned no frame for " + bounds);
                double scale = maxSide == 0 ? 1 : Math.Min(1, maxSide / (double)Math.Max(bounds.Width, bounds.Height));
                if (image.Width != Math.Max(1, (int)Math.Round(bounds.Width * scale)) || image.Height != Math.Max(1, (int)Math.Round(bounds.Height * scale)))
                {
                    image.Dispose();
                    throw new InvalidOperationException("Capture backend returned unexpected frame dimensions for " + bounds);
                }
                PhysicalCaptures++; CapturedPixels += (long)image.Width * image.Height;
                return image;
            }
            catch { CaptureFailures++; throw; }
            finally { CaptureMs += (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency; }
        }
        private static long Area(Rectangle r) => (long)r.Width * r.Height;
        private static void Validate(Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0) throw new ArgumentOutOfRangeException(nameof(r));
        }
        private void Check() { if (_disposed) throw new ObjectDisposedException(nameof(FrameCaptureBatch)); }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (Snapshot snapshot in _snapshots) snapshot.Image.Dispose();
            _snapshots.Clear();
        }
    }
}
