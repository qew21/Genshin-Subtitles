using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace GI_Subtitles.Services.OCR
{
    // UI-thread state. Times use the same wrapping millisecond clock as WM_INPUT.
    // A target owns the text pixels from before the click, not a live screen view.
    internal sealed class DialogueChoiceTracker : IDisposable
    {
        internal const int HoverMs = 160;
        internal const int FrameLifetimeMs = 500;
        // A short capture stall should not hide a translation already on screen.
        // Clicks still require a frame no older than FrameLifetimeMs.
        private const int PreviewLifetimeMs = 1000;
        private const int ClickCaptureMs = 100;
        private const int ConfirmWithinMs = 1200;
        private readonly List<Target> _cache = new List<Target>();
        private Mat _frame, _previous;
        private DialogueButtonLocator.Layout _layout, _previousLayout;
        private int _frameStart, _frameTime, _previousStart, _previousTime, _entered, _downTime, _missing;
        private int? _upTime, _lastSubtitleTime, _provisionalStart;
        private Point _down, _up;
        private Target _hover, _pressed;
        private bool _waitingForFrame, _hoverMissed;
        private Point? _anchor;
        private int _settledSince, _nextProbe, _emptyProbes;
        private bool _recorded;
        internal DialogueChoicePatterns Patterns { get; set; }
        internal bool Confirmed { get; private set; }
        // Compare the original mouse event time, even if WM_INPUT or OCR was delayed.
        // A late confirmation may still display its translation, but cannot enqueue speech.
        internal bool CanPlayConfirmedVoice => Confirmed &&
            (!_lastSubtitleTime.HasValue || unchecked(_downTime - _lastSubtitleTime.Value) > 0);
        internal void NoteSubtitleChanged(int timestamp) => _lastSubtitleTime = timestamp;
        internal bool TrackingClick => _pressed != null || _waitingForFrame;
        internal bool OverButton => _hover != null;

        // Called after Current() on the UI tick, only when a capture can start.
        // Keep checking a stationary cursor: a menu can appear underneath it.
        internal bool ShouldCapture(Point pointer, int now, bool familiar = false)
        {
            if (Confirmed) return false;
            // Only a known selection needs a post-release disappearance check.
            if (_pressed != null)
                return _upTime.HasValue && unchecked(now - _frameStart) >= 100;
            if (pointer.X < 0 || pointer.Y < 0)
            {
                _anchor = null;
                ClearFrames();
                return false;
            }
            if (_hover != null)
            {
                _anchor = null;
                return unchecked(now - _frameStart) >= (_hoverMissed ? 120 : 320);
            }
            if (!_anchor.HasValue || Math.Abs(_anchor.Value.X - pointer.X) > 6 ||
                Math.Abs(_anchor.Value.Y - pointer.Y) > 6)
            {
                _anchor = pointer;
                _settledSince = now;
                _nextProbe = unchecked(now + (familiar ? 40 : 80));
                _emptyProbes = 0;
                return false;
            }
            if (unchecked(now - _nextProbe) < 0) return false;
            // A hit goes through the hover path above. Back off repeated misses.
            int delay = _emptyProbes == 0 ? 240 : _emptyProbes == 1 ? 480 : 800;
            _emptyProbes = Math.Min(2, _emptyProbes + 1);
            _nextProbe = unchecked(now + delay);
            return true;
        }

        internal sealed class Target : IDisposable
        {
            internal readonly DialogueButtonLocator.Row Row;
            internal Rect Button => Row.Body;
            internal Rect Text => Row.Text;
            internal readonly Size FrameSize;
            internal readonly Mat Image;
            private readonly Mat _ink, _faintInk;
            private readonly int _inkCount;
            private bool _retriedMatch, _retryPending;
            internal bool NeedsOcr => Translation == null && (!Readable || _retryPending);
            internal string Translation, VoiceKey;
            internal bool Readable;
            internal int Attempts, RetryAt;

            internal Target(Mat frame, DialogueButtonLocator.Row row)
            {
                FrameSize = frame.Size();
                Row = row;
                using var crop = new Mat(frame, Text);
                Image = crop.Clone();
                _ink = Ink(Image, out _faintInk);
                _inkCount = Cv2.CountNonZero(_ink);
            }

            // A cursor or a fade on the first frame can produce confident OCR
            // with no translation. Give a different sample of the same row one
            // more try. A genuine dictionary miss must not trigger an OCR loop.
            internal void RefreshUnmatchedImage(Mat frame)
            {
                if (Translation != null || _retriedMatch || (!Readable && Attempts == 0)) return;
                using var crop = new Mat(frame, Text);
                if (Cv2.Norm(crop, Image) == 0) return;
                crop.CopyTo(Image);
                if (Readable)
                {
                    _retriedMatch = true;
                    _retryPending = true;
                }
            }

            internal Mat CopyForOcr()
            {
                _retryPending = false;
                // Small text from a downscaled game frame can fall below the
                // detector's working size. Keep tracking in frame coordinates.
                const int minHeight = 48;
                if (Image.Height >= minHeight) return Image.Clone();
                int scale = Math.Min(3, (minHeight + Image.Height - 1) / Image.Height);
                return Image.Resize(new Size(), scale, scale, InterpolationFlags.Cubic);
            }

            // Compare text strokes, not the scene visible through the translucent button.
            private static Mat Ink(Mat image, out Mat faint)
            {
                using var gray = new Mat();
                if (image.Channels() != 1) Cv2.CvtColor(image, gray, ColorConversionCodes.BGR2GRAY);
                var source = image.Channels() == 1 ? image : gray;
                // Reject low-contrast scenery moving behind translucent panels.
                // Both polarities produce the same mask when a row is highlighted.
                int side = Math.Max(7, (source.Height / 5) | 1);
                using var background = new Mat();
                Cv2.Blur(source, background, new Size(side, side));
                var mask = new Mat();
                if (Cv2.Mean(source).Val0 < 128) Cv2.Subtract(source, background, mask);
                else Cv2.Subtract(background, source, mask);
                int border = Math.Max(1, mask.Height / 12);
                using var top = mask.RowRange(0, border);
                using var bottom = mask.RowRange(mask.Height - border, mask.Height);
                top.SetTo(Scalar.Black);
                bottom.SetTo(Scalar.Black);
                // Faint pixels can support an existing stroke through a contrast
                // change, but cannot establish a match on their own.
                Cv2.MinMaxLoc(mask, out double _, out double peak);
                double threshold = Math.Min(65, Math.Max(16, peak / 2));
                faint = new Mat();
                Cv2.Threshold(mask, faint, threshold / 2, 255, ThresholdTypes.Binary);
                Cv2.Threshold(mask, mask, threshold, 255, ThresholdTypes.Binary);
                return mask;
            }

            internal bool SameText(Mat frame, double minimum, bool allowShift = false)
            {
                if (Text.Right > frame.Width || Text.Bottom > frame.Height) return false;
                using var crop = new Mat(frame, Text);
                if (_inkCount == 0) return Cv2.Norm(crop, Image) == 0;
                using var mask = Ink(crop, out Mat support);
                using var faint = support;
                int count = Cv2.CountNonZero(mask);
                double required = minimum * (_inkCount + count) / 2;
                if (Math.Min(_inkCount, count) < required) return false;
                using var common = new Mat();
                Cv2.BitwiseAnd(mask, _ink, common);
                int overlap = Cv2.CountNonZero(common);
                if (overlap >= required)
                    return SameLocalStrokes(mask, _ink, faint, _faintInk, _inkCount + count - 2 * overlap);
                if (!allowShift) return false;

                // Downsampling and highlight animations can shift a whole row by one
                // analysis pixel. Require a single consistent offset for all strokes.
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int w = mask.Width - Math.Abs(dx), h = mask.Height - Math.Abs(dy);
                    var current = new Rect(Math.Max(0, dx), Math.Max(0, dy), w, h);
                    var previous = new Rect(Math.Max(0, -dx), Math.Max(0, -dy), w, h);
                    using var a = new Mat(mask, current);
                    using var b = new Mat(_ink, previous);
                    Cv2.BitwiseAnd(a, b, common);
                    overlap = Cv2.CountNonZero(common);
                    if (overlap < required) continue;
                    using var faintA = new Mat(faint, current);
                    using var faintB = new Mat(_faintInk, previous);
                    if (SameLocalStrokes(a, b, faintA, faintB, _inkCount + count - 2 * overlap)) return true;
                }
                return false;
            }

            // A single changed digit can leave the whole row almost identical.
            // Ignore one-pixel edge jitter in either direction, then look for a
            // cluster of new or missing strokes in a sliding glyph-sized window.
            private static bool SameLocalStrokes(Mat a, Mat b, Mat faintA, Mat faintB, int differences)
            {
                int side = Math.Max(6, a.Height / 4);
                if (differences <= side) return true;

                using var nearA = new Mat();
                using var nearB = new Mat();
                using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
                Cv2.Dilate(faintA, nearA, kernel);
                Cv2.Dilate(faintB, nearB, kernel);
                Cv2.BitwiseAnd(nearA, nearB, nearA);
                Cv2.BitwiseOr(a, b, nearB);
                Cv2.Subtract(nearB, nearA, nearB);
                if (Cv2.CountNonZero(nearB) <= side) return true;

                // More than one full stroke rules out a lone moving panel edge.
                Cv2.BoxFilter(nearB, nearA, MatType.CV_32FC1, new Size(side, side),
                    normalize: false, borderType: BorderTypes.Constant);
                Cv2.MinMaxLoc(nearA, out double _, out double peak);
                return peak <= 255 * side;
            }

            public void Dispose()
            {
                Image.Dispose();
                _ink.Dispose();
                _faintInk.Dispose();
            }
        }

        private Target Locate(Mat frame, Point pointer, bool pressed = false)
        {
            if (frame == null || pointer.X < 0 || pointer.X >= frame.Width ||
                pointer.Y < 0 || pointer.Y >= frame.Height)
                return null;
            var layout = ReferenceEquals(frame, _frame) ? _layout : _previousLayout;
            var row = layout?.HitTest(pointer);
            if (row == null || (!pressed && !row.Paired && !row.Standalone &&
                Patterns?.Matches(frame.Size(), row.Body, row.Text) != true)) return null;
            for (int i = _cache.Count - 1; i >= 0; i--)
            {
                Target entry = _cache[i];
                if (entry.Button != row.Body || entry.Text != row.Text || entry.Row.Badge != row.Badge ||
                    entry.Row.Paired != row.Paired ||
                    !entry.SameText(frame, 0.84)) continue;
                _cache.RemoveAt(i);
                _cache.Add(entry);
                return entry;
            }
            var target = new Target(frame, row);
            _cache.Add(target);
            if (_cache.Count > 8)
            {
                if (_cache[0] == _hover) Hover(null, _frameTime);
                _cache[0].Dispose();
                _cache.RemoveAt(0);
            }
            return target;
        }

        private Target LocatePressedButton(Mat frame, Point pointer)
        {
            // Never confirm from the hover grace period alone. The event's frame must
            // still contain the text, or independently identify a button at the click.
            return frame != null && _hover != null && _hover.Row.Contains(pointer) &&
                _hover.SameText(frame, 0.84, allowShift: true) ? _hover : Locate(frame, pointer, pressed: true);
        }

        private Target CachedHit(Point pointer, int down, int through, int? after = null)
        {
            Target Hit(Mat frame, int started, int finished)
            {
                if (frame == null || unchecked(started - through) > 0 ||
                    (after.HasValue && unchecked(started - after.Value) <= 0)) return null;
                int age = unchecked(finished - down);
                return age >= -FrameLifetimeMs && age <= ClickCaptureMs ? LocatePressedButton(frame, pointer) : null;
            }

            // A capture ending on the same clock tick as the press may already
            // show the menu closing. Only look back when the latest frame is
            // ambiguous or later, never through a known pre-click disappearance.
            if (unchecked(_frameTime - down) >= 0)
            {
                var prior = Hit(_previous, _previousStart, _previousTime);
                if (prior != null) return prior;
            }
            return Hit(_frame, _frameStart, _frameTime);
        }

        internal void LearnConfirmed()
        {
            // A language pack may lack the option. In that case require both
            // confident OCR and a neighbouring choice in the pre-click frame.
            if (Patterns == null || !Confirmed || _recorded || _pressed == null || !_pressed.Readable ||
                (_pressed.Translation == null && !_pressed.Row.Paired)) return;
            _recorded = true;
            Patterns.Record(_pressed.FrameSize, _pressed.Button, _pressed.Text);
        }

        // Takes ownership. Only successful captures may count towards confirmation.
        internal void Observe(Mat frame, int captureStarted, Point pointer,
            DialogueButtonLocator.Layout layout = null, int? captureFinished = null)
        {
            _previous?.Dispose();
            _previous = _frame;
            _previousLayout = _layout;
            _previousStart = _frameStart;
            _previousTime = _frameTime;
            _frame = frame;
            _layout = layout ?? DialogueButtonLocator.Detect(frame);
            _frameStart = captureStarted;
            _frameTime = captureFinished ?? captureStarted;
            if (Confirmed) return;
            // A pre-click capture may finish analysis late. Only a capture that
            // finished before the press can disprove an existing hit. A capture
            // spanning the press may already show the menu closing.
            int age = unchecked(_frameTime - _downTime);
            if (_waitingForFrame || (_pressed != null && age < 0 && unchecked(_frameTime - _previousTime) > 0))
            {
                if (age < -FrameLifetimeMs) return;
                // With no hit yet, a short capture overlapping the press can
                // still supply the button even after a very fast release.
                bool tooLate = age > ClickCaptureMs || (_upTime.HasValue && unchecked(captureStarted - _upTime.Value) > 0);
                if (!tooLate)
                {
                    _pressed = LocatePressedButton(frame, _down);
                    // The actual release can precede its WM_INPUT notification.
                    if (_pressed != null && !_upTime.HasValue) _provisionalStart = captureStarted;
                }
                _waitingForFrame = !tooLate && _pressed == null;
                if (_pressed != null && _upTime.HasValue && !_pressed.Row.Contains(_up))
                    CancelClick();
            }
            if (_pressed != null)
            {
                if (!_upTime.HasValue || unchecked(captureStarted - _upTime.Value) <= 0) return;
                if (unchecked(_frameTime - _upTime.Value) > ConfirmWithinMs)
                {
                    CancelClick();
                    return;
                }
                // A missed outline, a hover tint, or a single bad frame isn't a selection.
                bool stillThere = _pressed.SameText(frame, 0.44, allowShift: true);
                _missing = stillThere ? 0 : _missing + 1;
                Confirmed = _missing >= 2;
                return;
            }
            // Keep the live target (and any OCR in flight) while its text remains.
            // The button outline and icon can disappear under hover effects.
            if (_hover != null && _hover.Row.Contains(pointer))
            {
                if (_hover.SameText(frame, 0.68, allowShift: true))
                {
                    _hover.RefreshUnmatchedImage(frame);
                    _hoverMissed = false;
                    return;
                }
                if (!_hoverMissed)
                {
                    _hoverMissed = true;
                    return;
                }
            }
            var target = Locate(frame, pointer);
            // Count pre-capture dwell once, but never carry it into a different
            // menu that appeared later at a stationary pointer.
            int entered = _hover == null && target != null && _anchor.HasValue &&
                target.Row.Contains(_anchor.Value) && _emptyProbes == 1 ? _settledSince : _frameTime;
            Hover(target, entered);
            if (target != null) _anchor = null;
        }

        private void Hover(Target target, int now)
        {
            _hoverMissed = false;
            if (target == _hover) return;
            _hover = target;
            _entered = now;
        }

        // A rejected press must not schedule an extra capture or enter the
        // waiting state. Pending confirmations from earlier clicks still run.
        internal bool Press(Point pointer, int timestamp, bool captureInFlight = false)
        {
            if (pointer.X < 0 || pointer.Y < 0 || Confirmed) return false;
            // Even a different row can be stale. Only a capture started after
            // the first release can replace a pending selection and its voice priority.
            bool pending = _pressed != null && _upTime.HasValue &&
                unchecked(timestamp - _upTime.Value) <= ConfirmWithinMs;
            var hit = CachedHit(pointer, timestamp, timestamp, pending ? _upTime : null);
            // A press never starts a capture. Reuse a fresh hover sample or a
            // sample already in flight, including a delayed input notification.
            if (hit == null && (pending || (!captureInFlight &&
                (_frame == null || unchecked(_frameStart - timestamp) <= 0)))) return false;

            CancelClick();
            _down = pointer;
            _downTime = timestamp;
            _pressed = hit;
            _waitingForFrame = _pressed == null;
            return true;
        }

        internal void Release(Point pointer, int timestamp)
        {
            if (Confirmed || !TrackingClick || _upTime.HasValue) return;
            if (pointer.X < 0 || pointer.Y < 0 || unchecked(timestamp - _downTime) < 0 ||
                (_provisionalStart.HasValue && unchecked(_provisionalStart.Value - timestamp) > 0))
            {
                CancelClick();
                return;
            }
            // Both mouse messages can arrive after the capture. Only now do we
            // know which frames started during the press, before the release.
            if (_waitingForFrame && unchecked(_frameStart - _downTime) > 0)
            {
                _pressed = CachedHit(_down, _downTime, timestamp);
                _waitingForFrame = _pressed == null;
            }
            if (_pressed != null && !_pressed.Row.Contains(pointer))
            {
                CancelClick();
                return;
            }
            _up = pointer;
            _upTime = timestamp;
        }

        private void CancelClick()
        {
            _pressed = null;
            _recorded = false;
            _waitingForFrame = false;
            _upTime = null;
            _provisionalStart = null;
            _missing = 0;
            Confirmed = false;
        }

        internal Target Current(Point pointer, int now)
        {
            if (!Confirmed && TrackingClick && (unchecked(now - (_upTime ?? _downTime)) >
                (_upTime.HasValue ? ConfirmWithinMs : 3000)))
                CancelClick();
            if (_hover != null && (!_hover.Row.Contains(pointer) ||
                unchecked(now - _frameTime) > (_hover.Translation != null ? PreviewLifetimeMs : FrameLifetimeMs)))
                Hover(null, now);
            if (TrackingClick) return _pressed;
            return unchecked(now - _entered) >= HoverMs ? _hover : null;
        }

        private void ClearFrames()
        {
            _frame?.Dispose();
            _previous?.Dispose();
            _frame = _previous = null;
            _layout = _previousLayout = null;
        }

        public void Dispose()
        {
            CancelClick();
            _lastSubtitleTime = null;
            _hover = null;
            _hoverMissed = false;
            _anchor = null;
            ClearFrames();
            foreach (Target entry in _cache) entry.Dispose();
            _cache.Clear();
        }
    }
}
