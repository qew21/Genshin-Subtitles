using System;
using System.Collections.Generic;
using System.IO;
using GI_Subtitles.Core.Config;
using OpenCvSharp;

namespace GI_Subtitles.Services.OCR
{
    // Store bounded averages of confirmed button rectangles, never cursor samples,
    // screenshots, OCR content or a timeline. All coordinates are client-relative.
    internal sealed class DialogueChoicePatterns
    {
        private const int Limit = 12;
        private const int Mature = 2;
        private readonly IConfigMap _config;
        private readonly string _key;
        private readonly DialogueChoiceArea? _area;
        private readonly List<Row> _rows;

        private sealed class Row
        {
            public int Count { get; set; }
            public double Left { get; set; }
            public double Right { get; set; }
            public double CenterY { get; set; }
            public double Height { get; set; }
            public double TextLeft { get; set; }

            internal bool Valid => Count >= 1 && Count <= 24 &&
                Left >= 0 && Left < Right && Right <= 1 && TextLeft >= Left && TextLeft < Right &&
                Height > 0 && Height <= 1 && CenterY >= 0 && CenterY <= 1;

            internal bool Similar(Row other) =>
                Math.Abs(CenterY - other.CenterY) <= Height * 0.48 &&
                Math.Abs(Height - other.Height) <= Height * 0.32 &&
                Math.Abs(Left - other.Left) <= (Right - Left) * 0.17 &&
                Math.Abs(Right - other.Right) <= (Right - Left) * 0.20 &&
                Math.Abs(TextLeft - other.TextLeft) <= (Right - Left) * 0.10;

            internal static Row Measure(Size size, Rect button, Rect text) => new Row
            {
                Count = 1,
                Left = button.Left / (double)size.Width,
                Right = button.Right / (double)size.Width,
                CenterY = (button.Top + button.Bottom) / (2.0 * size.Height),
                Height = button.Height / (double)size.Height,
                TextLeft = text.Left / (double)size.Width
            };
        }

        private static string Key(string game)
        {
            if (string.IsNullOrWhiteSpace(game)) throw new ArgumentException("A game is required.", nameof(game));
            return "DialogueChoicePatternsV1." + game;
        }

        internal DialogueChoicePatterns(IConfigMap config, string game, DialogueChoiceArea? area = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _key = Key(game);
            _area = area;
            _rows = config.Contains(_key) ? config.Get<List<Row>>(_key, null) : new List<Row>();
            if (_rows == null || _rows.Count > Limit || _rows.Exists(row => row == null || !row.Valid))
                throw new InvalidDataException($"Invalid {_key}. Turn dialogue option recognition off and on to reset it.");
        }

        internal static void Forget(IConfigMap config, string game) => config.Remove(Key(game));

        internal bool Contains(Size size, Point pointer)
        {
            double x = pointer.X / (double)size.Width, y = pointer.Y / (double)size.Height;
            foreach (Row row in _rows)
                if (row.Count >= Mature && x >= row.Left && x <= row.Right &&
                    Math.Abs(y - row.CenterY) < row.Height * 0.6) return true;
            return false;
        }

        private Row Measure(Size size, Rect button, Rect text)
        {
            if (!_area.HasValue) return Row.Measure(size, button, text);
            var area = _area.Value;
            if (area.FrameSize != size) throw new ArgumentException("Dialogue frame does not match the active game window.", nameof(size));
            return Row.Measure(area.ClientSize, area.ToClient(button), area.ToClient(text));
        }

        internal bool Matches(Size size, Rect button, Rect text)
        {
            var sample = Measure(size, button, text);
            return _rows.Exists(row => row.Count >= Mature && row.Similar(sample));
        }

        internal void Record(Size size, Rect button, Rect text)
        {
            var sample = Measure(size, button, text);
            if (!sample.Valid) throw new InvalidDataException("Invalid dialogue button measurement.");
            int index = _rows.FindIndex(row => row.Similar(sample));
            if (index >= 0)
            {
                Row row = _rows[index];
                if (row.Count == 24 && Math.Abs(row.CenterY - sample.CenterY) < 0.005 &&
                    Math.Abs(row.Left - sample.Left) < 0.005 && Math.Abs(row.Height - sample.Height) < 0.005 &&
                    Math.Abs(row.Right - sample.Right) < 0.005 && Math.Abs(row.TextLeft - sample.TextLeft) < 0.005)
                    return;
                sample.Count = Math.Min(24, row.Count + 1);
                sample.Left = row.Left + (sample.Left - row.Left) / sample.Count;
                sample.Right = row.Right + (sample.Right - row.Right) / sample.Count;
                sample.CenterY = row.CenterY + (sample.CenterY - row.CenterY) / sample.Count;
                sample.Height = row.Height + (sample.Height - row.Height) / sample.Count;
                sample.TextLeft = row.TextLeft + (sample.TextLeft - row.TextLeft) / sample.Count;
                _rows.RemoveAt(index);
            }
            else if (_rows.Count == Limit)
            {
                int weakest = 0;
                for (int i = 1; i < _rows.Count; i++)
                    if (_rows[i].Count < _rows[weakest].Count) weakest = i;
                _rows.RemoveAt(weakest);
            }
            _rows.Add(sample);
            _config.Set(_key, _rows);
        }
    }
}
