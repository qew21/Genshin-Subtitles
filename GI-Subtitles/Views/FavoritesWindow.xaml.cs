using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GI_Subtitles.Common;
using GI_Subtitles.Core.Config;
using GI_Subtitles.Core.Favorites;
using GI_Subtitles.Models;

namespace GI_Subtitles.Views
{
    public partial class FavoritesWindow : Window
    {
        private readonly FavoriteStore _store;
        private readonly Dictionary<string, string> _names;
        private List<Card> _all;
        private bool _updating;

        private sealed class Card
        {
            public Favorite Item { get; set; }
            public string GameName { get; set; }
        }

        internal static void Open(Window owner, IEnumerable<GameMetadata> games)
        {
            var window = Application.Current.Windows.OfType<FavoritesWindow>().FirstOrDefault();
            if (window == null)
            {
                window = new FavoritesWindow(FavoriteStore.Default, games, Config.Get("UILang", "zh-CN"))
                {
                    Owner = owner
                };
                window.Show();
            }
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            window.Query.Focus();
        }

        internal static string Save(Dialogue dialogue, FavoriteStore store = null)
        {
            if (dialogue == null) return "Favorites_None";
            try
            {
                return (store ?? FavoriteStore.Default).Add(dialogue) ? "Favorites_Saved" : "Favorites_Exists";
            }
            catch (Exception ex)
            {
                Logger.Log.Error(ex);
                return "Favorites_Error";
            }
        }

        internal FavoritesWindow(FavoriteStore store, IEnumerable<GameMetadata> games, string language)
        {
            _store = store;
            _names = new Dictionary<string, string>();
            foreach (var game in games)
                if (game.DisplayNames != null && game.DisplayNames.TryGetValue(language, out var name))
                    _names[game.Name] = name;
            InitializeComponent();
            ConfirmRemoval = () => MessageBox.Show(this, (string)FindResource("Favorites_Confirm"), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
            Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.9);
            _store.Changed += Reload;
            Closed += (s, e) => _store.Changed -= Reload;
            Reload();
        }

        private void Reload()
        {
            _updating = true;
            try
            {
                _all = _store.Read().Select(item => new Card
                {
                    Item = item,
                    GameName = _names.TryGetValue(item.Text.Game, out var name) ? name : item.Text.Game
                }).ToList();
                RefreshChoices(Games, "Favorites_Games", _all.Select(x => x.GameName));
                RefreshChoices(Languages, "Favorites_Pairs", _all.Select(x => x.Item.Text.Pair));
                Retry.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                _all = null;
                Cards.ItemsSource = null;
                Empty.Visibility = Visibility.Collapsed;
                CountLabel.Text = "";
                ShowError(ex);
            }
            finally { _updating = false; }
            ApplyFilters();
        }

        private void RefreshChoices(ComboBox box, string resource, IEnumerable<string> values)
        {
            string previous = box.SelectedItem as string;
            var options = values.Distinct().OrderBy(x => x).ToList();
            options.Insert(0, (string)FindResource(resource));
            box.ItemsSource = options;
            box.SelectedIndex = Math.Max(0, options.IndexOf(previous));
        }

        private void FilterChanged(object sender, RoutedEventArgs e) => ApplyFilters();

        private void ApplyFilters()
        {
            if (_updating || _all == null) return;
            var visible = _all.Where(x =>
                (Games.SelectedIndex <= 0 || x.GameName == (string)Games.SelectedItem) &&
                (Languages.SelectedIndex <= 0 || x.Item.Text.Pair == (string)Languages.SelectedItem) &&
                x.Item.Matches(Query.Text, x.GameName)).ToList();
            Cards.ItemsSource = visible;
            CountLabel.Text = string.Format((string)FindResource("Favorites_Count"), visible.Count, _all.Count);
            Empty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyTitle.Text = (string)FindResource(_all.Count == 0 ? "Favorites_Empty" : "Favorites_NoResults");
            EmptyTip.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Status.Text = "";
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            _updating = true;
            Query.Clear();
            Games.SelectedIndex = Languages.SelectedIndex = 0;
            _updating = false;
            ApplyFilters();
            Query.Focus();
        }

        private void ShowError(Exception ex)
        {
            Logger.Log.Error(ex);
            Retry.Visibility = Visibility.Visible;
            Status.Foreground = Brushes.Firebrick;
            Status.Text = ex.Message;
        }

        private void Retry_Click(object sender, RoutedEventArgs e) => Reload();

        internal Action<string> CopyText { get; set; } = Clipboard.SetText;
        internal Func<bool> ConfirmRemoval { get; set; }

        private void Copy_Click(object sender, RoutedEventArgs e) =>
            Copy(((FrameworkElement)sender).DataContext as Card);

        private void Copy(Card card)
        {
            if (card == null) return;
            try
            {
                CopyText(card.Item.Text.CopyText);
                Status.Foreground = Brushes.SteelBlue;
                Status.Text = (string)FindResource("Favorites_Copied");
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (!(((FrameworkElement)sender).DataContext is Card card)) return;
            if (!ConfirmRemoval()) return;
            try { _store.Remove(card.Item.Id); }
            catch (Exception ex) { ShowError(ex); }
        }

        private void OnPreviewKey(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.F)
            {
                Query.Focus();
                Query.SelectAll();
                e.Handled = true;
            }
            if (e.Key == Key.C && Cards.IsKeyboardFocusWithin && Cards.SelectedItem is Card card)
            {
                Copy(card);
                e.Handled = true;
            }
        }
    }
}
