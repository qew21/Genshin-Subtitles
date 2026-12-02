using System;
using System.Linq;
using System.Windows;

namespace GI_Subtitles.Core.UI
{
    internal static class UiLanguageResources
    {
        private static readonly string[] PreviewKeys =
        {
            "SubtitleLayout_Missing", "SubtitleLayout_Region", "SubtitleLayout_DarkRegion",
            "SubtitleLayout_ChoiceRegion", "SubtitleLayout_Status", "SubtitleLayout_Fits",
            "SubtitleLayout_Overflow", "SubtitleLayout_Sample", "SubtitleLayout_Light",
            "SubtitleLayout_Dark", "SubtitleLayout_Busy", "SubtitleLayout_Rule"
        };

        internal static ResourceDictionary Load(string culture)
        {
            string language = culture == "en-US" || culture == "ja-JP" ? culture : "zh-CN";
            var replacement = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/GI-Subtitles;component/Resources/Strings." + language + ".xaml", UriKind.Absolute)
            };
            foreach (string key in PreviewKeys)
                if (!(replacement[key] is string))
                    throw new InvalidOperationException("UI language resource '" + key + "' is missing or invalid in " + replacement.Source);
            return replacement;
        }

        internal static void Replace(ResourceDictionary resources, string culture)
        {
            if (resources == null) throw new ArgumentNullException(nameof(resources));
            // Load and validate before touching the live tree. DynamicResource callbacks
            // can run synchronously for either Add or Remove, so never leave a gap.
            ResourceDictionary replacement = Load(culture);
            var previous = resources.MergedDictionaries.Where(d => d.Source != null &&
                d.Source.OriginalString.Replace('\\', '/').Contains("Resources/Strings.")).ToArray();
            resources.MergedDictionaries.Add(replacement);
            foreach (ResourceDictionary dictionary in previous) resources.MergedDictionaries.Remove(dictionary);
        }
    }
}
