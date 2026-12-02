using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GI_Subtitles.Core.Overlay
{
    public sealed class SubtitleTextLayoutResult
    {
        public double FontSize { get; internal set; }
        public bool Fits { get; internal set; }
    }

    public static class SubtitleTextLayout
    {
        public const int MinimumFontSize = 18;
        private sealed class Cache
        {
            public string Key;
            public SubtitleTextLayoutResult Result;
        }
        private static readonly ConditionalWeakTable<TextBlock, Cache> Results = new ConditionalWeakTable<TextBlock, Cache>();

        // Measure unconstrained height using WPF's own wrapping and typography, not character counts.
        public static SubtitleTextLayoutResult Apply(TextBlock block, double width, double height, double preferredSize)
        {
            if (block == null) throw new ArgumentNullException(nameof(block));
            if (width <= 0 || height <= 0 || preferredSize <= 0 ||
                double.IsNaN(width + height + preferredSize) || double.IsInfinity(width + height + preferredSize))
                throw new ArgumentOutOfRangeException(nameof(width), "Subtitle dimensions and font size must be finite and positive.");
            string key = string.Join("|", block.Text, width.ToString("R"), height.ToString("R"),
                preferredSize.ToString("R"), block.FontFamily.Source, block.FontWeight, block.FontStyle,
                block.FontStretch, block.Padding, block.FlowDirection, block.Language,
                block.LineHeight, block.LineStackingStrategy, block.TextWrapping, TextOptions.GetTextFormattingMode(block));
            Cache cache = Results.GetValue(block, _ => new Cache());
            if (cache.Key == key)
            {
                block.FontSize = cache.Result.FontSize;
                return cache.Result;
            }
            var measure = new TextBlock
            {
                Text = block.Text, FontFamily = block.FontFamily, FontWeight = block.FontWeight,
                FontStyle = block.FontStyle, FontStretch = block.FontStretch, Padding = block.Padding,
                TextWrapping = block.TextWrapping, TextAlignment = block.TextAlignment,
                FlowDirection = block.FlowDirection, Language = block.Language,
                LineHeight = block.LineHeight, LineStackingStrategy = block.LineStackingStrategy
            };
            TextOptions.SetTextFormattingMode(measure, TextOptions.GetTextFormattingMode(block));
            Func<double, bool> fits = size =>
            {
                measure.FontSize = size;
                measure.Measure(new Size(width, double.PositiveInfinity));
                return measure.DesiredSize.Height <= height + 0.25 && measure.DesiredSize.Width <= width + 0.25;
            };
            double selected = preferredSize;
            bool didFit = fits(selected);
            if (!didFit)
            {
                int lower = (int)Math.Min(MinimumFontSize, preferredSize), upper = (int)Math.Floor(preferredSize);
                selected = lower;
                didFit = fits(lower);
                if (didFit)
                {
                    while (lower <= upper)
                    {
                        int mid = (lower + upper) / 2;
                        if (fits(mid)) { selected = mid; lower = mid + 1; }
                        else upper = mid - 1;
                    }
                }
            }
            block.FontSize = selected;
            cache.Key = key;
            cache.Result = new SubtitleTextLayoutResult { FontSize = selected, Fits = didFit };
            return cache.Result;
        }
    }
}
