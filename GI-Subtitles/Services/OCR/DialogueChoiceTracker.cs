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
        private const int ConfirmWithinMs = 1200;
        private readonly List<Target> _cache = new List<Target>();
        private Mat _frame, _previous;
        private int _frameTime, _previousTime, _entered, _downTime, _missing;
        private int? _upTime, _lastSubtitleTime;
        private Point _down, _up;
        private Target _hover, _pressed;
        private bool _waitingForFrame, _hoverMissed;
        internal bool Confirmed { get; private set; }
        // Compare the original mouse event time, even if WM_INPUT or OCR was delayed.
        // A late confirmation may still display its translation, but cannot enqueue speech.
        internal bool CanPlayConfirmedVoice => Confirmed &&
            (!_lastSubtitleTime.HasValue || unchecked(_downTime - _lastSubtitleTime.Value) > 0);
        internal void NoteSubtitleChanged(int timestamp) => _lastSubtitleTime = timestamp;
        internal bool TrackingClick => _pressed != null || _waitingForFrame;
        internal bool OverButton => _hover != null;

        internal sealed class Target : IDisposable
        {
            internal readonly Rect Button, Text;
            internal readonly Mat Image;
            private readonly Mat _ink;
            private readonly int _inkCount;
            internal string Translation, VoiceKey;
            internal int Attempts, RetryAt;

            internal Target(Mat frame, Rect button, Rect text)
            {
                Button = button;
                Text = text;
                using var crop = new Mat(frame, text);
                Image = crop.Clone();
                _ink = Ink(Image);
                _inkCount = Cv2.CountNonZero(_ink);
            }

            // Compare text strokes, not the scene visible through the translucent button.
            private static Mat Ink(Mat image)
            {
                using var gray = new Mat();
                if (image.Channels() != 1) Cv2.CvtColor(image, gray, ColorConversionCodes.BGR2GRAY);
                var mask = new Mat();
                // A highlighted button can swap dark and light. Stroke edges
                // survive this inversion; raw white-pixel counts do not.
                Cv2.Canny(image.Channels() == 1 ? image : gray, mask, 100, 210);
                int border = Math.Max(1, mask.Height / 12);
                using var top = mask.RowRange(0, border);
                using var bottom = mask.RowRange(mask.Height - border, mask.Height);
                top.SetTo(Scalar.Black);
                bottom.SetTo(Scalar.Black);
                return mask;
            }

            internal bool SameText(Mat frame, double minimum, bool allowShift = false)
            {
                if (Text.Right > frame.Width || Text.Bottom > frame.Height || _inkCount == 0) return false;
                using var crop = new Mat(frame, Text);
                using var mask = Ink(crop);
                int count = Cv2.CountNonZero(mask);
                double required = minimum * (_inkCount + count) / 2;
                if (Math.Min(_inkCount, count) < required) return false;
                using var common = new Mat();
                Cv2.BitwiseAnd(mask, _ink, common);
                if (Cv2.CountNonZero(common) >= required) return true;
                if (!allowShift) return false;

                // Downsampling and highlight animations can shift a whole row by one
                // analysis pixel. Require a single consistent offset for all strokes.
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int w = mask.Width - Math.Abs(dx), h = mask.Height - Math.Abs(dy);
                    using var a = new Mat(mask, new Rect(Math.Max(0, dx), Math.Max(0, dy), w, h));
                    using var b = new Mat(_ink, new Rect(Math.Max(0, -dx), Math.Max(0, -dy), w, h));
                    Cv2.BitwiseAnd(a, b, common);
                    if (Cv2.CountNonZero(common) >= required) return true;
                }
                return false;
            }

            public void Dispose()
            {
                Image.Dispose();
                _ink.Dispose();
            }
        }

        private Target Locate(Mat frame, Point pointer)
        {
            if (frame == null || pointer.X < frame.Width * 2 / 5 || pointer.X >= frame.Width ||
                pointer.Y < 0 || pointer.Y >= frame.Height ||
                !DialogueButtonLocator.TryLocate(frame, pointer, out Rect button, out Rect text))
                return null;
            for (int i = _cache.Count - 1; i >= 0; i--)
            {
                Target entry = _cache[i];
                if (!entry.Button.Contains(pointer) || Math.Abs(entry.Button.Y - button.Y) > 4 ||
                    !entry.SameText(frame, 0.84)) continue;
                _cache.RemoveAt(i);
                _cache.Add(entry);
                return entry;
            }
            var target = new Target(frame, button, text);
            _cache.Add(target);
            if (_cache.Count > 8)
            {
                if (_cache[0] == _hover) Hover(null, _frameTime);
                _cache[0].Dispose();
                _cache.RemoveAt(0);
            }
            return target;
        }

        private Target LocatePressedButton(Mat frame)
        {
            // Never confirm from the hover grace period alone. The event's frame must
            // still contain the text, or independently identify a button at the click.
            if (frame != null && _hover != null && _hover.Button.Contains(_down) &&
                _hover.SameText(frame, 0.84, allowShift: true)) return _hover;
            return Locate(frame, _down);
        }

        // Takes ownership. Only successful captures may count towards confirmation.
        internal void Observe(Mat frame, int captured, Point pointer)
        {
            _previous?.Dispose();
            _previous = _frame;
            _previousTime = _frameTime;
            _frame = frame;
            _frameTime = captured;
            if (Confirmed) return;
            if (_waitingForFrame)
            {
                // A capture may already have started when the input message arrived.
                int age = unchecked(captured - _downTime);
                if (age < -FrameLifetimeMs) return;
                bool tooLate = age > 100 || (_upTime.HasValue && unchecked(captured - _upTime.Value) > 0);
                if (!tooLate) _pressed = LocatePressedButton(frame);
                _waitingForFrame = !tooLate && _pressed == null;
                if (_pressed != null && _upTime.HasValue && !_pressed.Button.Contains(_up))
                    CancelClick();
            }
            if (_pressed != null)
            {
                if (!_upTime.HasValue || unchecked(captured - _upTime.Value) <= 0) return;
                if (unchecked(captured - _upTime.Value) > ConfirmWithinMs)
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
            if (_hover != null && _hover.Button.Contains(pointer))
            {
                if (_hover.SameText(frame, 0.68, allowShift: true))
                {
                    _hoverMissed = false;
                    return;
                }
                if (!_hoverMissed)
                {
                    _hoverMissed = true;
                    return;
                }
            }
            Hover(Locate(frame, pointer), captured);
        }

        private void Hover(Target target, int now)
        {
            _hoverMissed = false;
            if (target == _hover) return;
            _hover = target;
            _entered = now;
        }

        internal void Press(Point pointer, int timestamp)
        {
            if (Confirmed) return;
            CancelClick();
            _down = pointer;
            _downTime = timestamp;
            // Don't look through a newer pre-click frame in which the old menu is gone.
            bool latest = unchecked(timestamp - _frameTime) >= 0;
            int age = unchecked(timestamp - (latest ? _frameTime : _previousTime));
            if (age >= 0 && age <= FrameLifetimeMs)
                _pressed = LocatePressedButton(latest ? _frame : _previous);
            _waitingForFrame = _pressed == null;
        }

        internal void Release(Point pointer, int timestamp)
        {
            if (Confirmed || !TrackingClick || _upTime.HasValue) return;
            if (unchecked(timestamp - _downTime) < 0 || (_pressed != null && !_pressed.Button.Contains(pointer)))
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
            _waitingForFrame = false;
            _upTime = null;
            _missing = 0;
            Confirmed = false;
        }

        internal Target Current(Point pointer, int now)
        {
            if (!Confirmed && TrackingClick && (unchecked(now - (_upTime ?? _downTime)) >
                (_upTime.HasValue ? ConfirmWithinMs : 3000)))
                CancelClick();
            if (_hover != null && (!_hover.Button.Contains(pointer) ||
                unchecked(now - _frameTime) > (_hover.Translation != null ? PreviewLifetimeMs : FrameLifetimeMs)))
                Hover(null, now);
            if (TrackingClick) return _pressed;
            return unchecked(now - _entered) >= HoverMs ? _hover : null;
        }

        public void Dispose()
        {
            CancelClick();
            _lastSubtitleTime = null;
            _hover = null;
            _hoverMissed = false;
            _frame?.Dispose();
            _previous?.Dispose();
            _frame = _previous = null;
            foreach (Target entry in _cache) entry.Dispose();
            _cache.Clear();
        }
    }
}
