using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GI_Subtitles.Core.Config;
using GI_Subtitles.Core.Overlay;

namespace GI_Subtitles.Views
{
    public partial class SettingsWindow
    {
        private bool _refreshingSubtitlePreview;
        private sealed class PreviewRegion
        {
            public string Label { get; set; }
            public string Key { get; set; }
            public OverlayRect Rect { get; set; }
            public override string ToString() => Label;
        }

        private void RefreshSubtitlePreviewRegions()
        {
            if (_subtitleStyleInitializing || SubtitlePreviewRegion == null || _refreshingSubtitlePreview) return;
            _refreshingSubtitlePreview = true;
            string selected = (SubtitlePreviewRegion.SelectedItem as PreviewRegion)?.Key;
            var regions = new List<PreviewRegion>();
            for (int i = 0; i < _overlaySession.Pairs.Count; i++)
            {
                RegionPair pair = _overlaySession.Pairs[i];
                if (pair.Display.IsValid) regions.Add(new PreviewRegion
                {
                    Key = "pair-" + pair.Id, Rect = pair.Display,
                    Label = string.Format((string)FindResource("SubtitleLayout_Region"), i + 1)
                });
            }
            if (_overlaySession.DarkScreenDisplay.IsValid) regions.Add(new PreviewRegion
                { Key = "dark", Rect = _overlaySession.DarkScreenDisplay, Label = (string)FindResource("SubtitleLayout_DarkRegion") });
            if (_overlaySession.DialogueOptionDisplay.IsValid) regions.Add(new PreviewRegion
                { Key = "choice", Rect = _overlaySession.DialogueOptionDisplay, Label = (string)FindResource("SubtitleLayout_ChoiceRegion") });
            SubtitlePreviewRegion.ItemsSource = regions;
            SubtitlePreviewRegion.SelectedItem = regions.Find(r => r.Key == selected) ?? (regions.Count > 0 ? regions[0] : null);
            _refreshingSubtitlePreview = false;
            UpdateSubtitleLayoutPreview();
        }

        private void SubtitlePreview_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSubtitleLayoutPreview();
        private void SubtitlePreview_TextChanged(object sender, TextChangedEventArgs e) => UpdateSubtitleLayoutPreview();
        private void SubtitlePreview_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSubtitleLayoutPreview();

        private void UpdateSubtitleLayoutPreview()
        {
            if (_subtitleStyleInitializing || _refreshingSubtitlePreview || SubtitlePreviewStatus == null || SubtitlePreviewInput == null) return;
            var region = SubtitlePreviewRegion.SelectedItem as PreviewRegion;
            if (region == null)
            {
                SubtitlePreviewViewbox.Visibility = Visibility.Collapsed;
                SubtitlePreviewStatus.Text = (string)FindResource("SubtitleLayout_Missing");
                return;
            }
            SubtitlePreviewViewbox.Visibility = Visibility.Visible;
            double dpi = _mainWindow.SubtitleDisplayScale(region.Rect);
            double width = region.Rect.Width / dpi, height = region.Rect.Height / dpi;
            SubtitlePreviewFrame.Width = width;
            SubtitlePreviewFrame.Height = height;
            SubtitleStylePreview.Text = SubtitlePreviewInput.Text;
            SubtitleStylePreview.FontFamily = new FontFamily(Config.Get("Font", "Microsoft YaHei"));
            SubtitleStylePreviewBorder.Background = SubtitlePreviewScene.SelectedIndex == 1
                ? (Brush)new SolidColorBrush(Color.FromRgb(26, 33, 45))
                : SubtitlePreviewScene.SelectedIndex == 2 ? (Brush)new LinearGradientBrush(Color.FromRgb(58, 89, 55), Color.FromRgb(186, 201, 126), 35)
                : new SolidColorBrush(Color.FromRgb(226, 234, 240));
            SubtitleTextLayoutResult fit = SubtitleTextLayout.Apply(SubtitleStylePreview, width, height, Config.Get("Size", 20));
            double previewWidth = Math.Max(1, SubtitleStylePreviewBorder.ActualWidth - 24);
            double zoom = Math.Min(1, Math.Min(previewWidth / width, 300 / height));
            SubtitlePreviewStatus.Text = string.Format(CultureInfo.CurrentUICulture,
                (string)FindResource("SubtitleLayout_Status"), region.Rect.Width, region.Rect.Height,
                Math.Round(width, 1), Math.Round(height, 1), Math.Round(zoom * 100), fit.FontSize)
                + "  " + (string)FindResource(fit.Fits ? "SubtitleLayout_Fits" : "SubtitleLayout_Overflow");
        }
    }
}
