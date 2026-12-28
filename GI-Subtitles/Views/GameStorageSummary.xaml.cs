using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GI_Subtitles.Core.Storage;
using static GI_Subtitles.Views.GameStorageWindow;

namespace GI_Subtitles.Views
{
    public partial class GameStorageSummary : UserControl
    {
        public GameStorageSummary() { InitializeComponent(); }

        public event RoutedEventHandler RefreshRequested;
        public event RoutedEventHandler MoveRequested;
        private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, e);
        private void Move_Click(object sender, RoutedEventArgs e) => MoveRequested?.Invoke(this, e);

        internal void ShowLoading(string name)
        {
            Reset(name);
            RefreshButton.IsEnabled = false;
            Notice.Foreground = Brushes.DimGray;
            Notice.SetResourceReference(TextBlock.TextProperty, "Storage_Checking");
        }

        internal void ShowError(string name, string error)
        {
            Reset(name);
            RefreshButton.IsEnabled = true;
            Notice.Foreground = Brushes.Firebrick;
            Notice.Text = error;
        }

        private void Reset(string name)
        {
            SelectedName.Text = name;
            SelectedSize.Text = AllSize.Text = CFree.Text = "—";
            GameRows.ItemsSource = null;
            Folder.Text = "";
            Notice.Visibility = Visibility.Visible;
            Breakdown.Visibility = Visibility.Collapsed;
        }

        internal void ShowUsage(GameStorageUsage usage, string game, IReadOnlyDictionary<string, string> names)
        {
            string Display(string id) => names.TryGetValue(id, out string name) ? name : id;
            SelectedName.Text = Display(game);
            SelectedSize.Text = SizeLabel(usage.BytesByGame[game]);
            AllSize.Text = SizeLabel(usage.TotalBytes);
            CFree.Text = SizeLabel(usage.FreeBytesOnC);
            MoveButton.SetResourceReference(ContentControl.ContentProperty,
                usage.IsDefault ? "Storage_Move" : "Storage_Choose");
            Folder.Text = usage.Location;
            GameRows.ItemsSource = usage.BytesByGame.OrderByDescending(pair => pair.Value)
                .ThenBy(pair => Display(pair.Key)).Select(pair => new
                {
                    Name = Display(pair.Key),
                    Size = SizeLabel(pair.Value)
                }).ToArray();
            Notice.Visibility = Visibility.Collapsed;
            Breakdown.Visibility = Visibility.Visible;
            RefreshButton.IsEnabled = true;
        }
    }
}
