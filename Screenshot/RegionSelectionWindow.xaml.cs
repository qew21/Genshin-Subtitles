using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Screenshot
{
    public partial class RegionSelectionWindow
    {
        private Point? _selectionStartPos;

        public RegionSelectionWindow()
        {
            InitializeComponent();

            Loaded += (s, e) => { if (ShowActivated) Activate(); };
        }

        public Rect? SelectedRegion { get; private set; }
        internal Rect? SelectedPixels { get; private set; }

        // Convert while the HWND still exists. The primary monitor's DPI may
        // differ from that of this spanning window.
        internal Rect ToScreenPixels(Rect local)
        {
            local.Intersect(new Rect(RenderSize));
            if (local.IsEmpty || local.Width <= 0 || local.Height <= 0) return Rect.Empty;
            var a = PointToScreen(local.TopLeft);
            var b = PointToScreen(local.BottomRight);
            return new Rect(new Point(Math.Round(a.X), Math.Round(a.Y)),
                new Point(Math.Round(b.X), Math.Round(b.Y)));
        }

        internal void PlacePrompt(System.Drawing.Rectangle monitor)
        {
            var origin = PointFromScreen(new Point(monitor.Left, monitor.Top));
            Canvas.SetLeft(PromptPanel, origin.X + 32);
            Canvas.SetTop(PromptPanel, origin.Y + 32);
        }

        public string Prompt
        {
            get { return PromptLabel.Text; }
            set
            {
                PromptLabel.Text = value ?? string.Empty;
                PromptPanel.Visibility = string.IsNullOrWhiteSpace(value)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
        }

        public string SkipButtonText
        {
            get { return SkipButton.Content as string; }
            set
            {
                SkipButton.Content = value ?? string.Empty;
                SkipButton.Visibility = string.IsNullOrWhiteSpace(value)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
        }

        public bool WasSkipped { get; private set; }

        private void SkipButton_Click(object sender, RoutedEventArgs e)
        {
            WasSkipped = true;
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            Close();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            if (SkipButton != null && SkipButton.IsMouseOver)
            {
                return;
            }

            _selectionStartPos = e.GetPosition(this);

            Mouse.Capture(this);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);

            if (!Equals(Mouse.Captured, this) || _selectionStartPos == null)
            {
                return;
            }

            SelectedRegion = new Rect(_selectionStartPos.Value, e.GetPosition(this));
            SelectedPixels = ToScreenPixels(SelectedRegion.Value);

            _selectionStartPos = null;

            Mouse.Capture(null);

            Close();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (!Equals(Mouse.Captured, this) || _selectionStartPos == null)
            {
                return;
            }

            var position = e.GetPosition(this);

            var left = Math.Min(_selectionStartPos.Value.X, position.X);
            var top = Math.Min(_selectionStartPos.Value.Y, position.Y);

            Canvas.SetLeft(SelectionImage, -left);
            Canvas.SetTop(SelectionImage, -top);

            Canvas.SetLeft(SelectionBorder, left);
            Canvas.SetTop(SelectionBorder, top);
            SelectionBorder.Width = Math.Abs(position.X - _selectionStartPos.Value.X);
            SelectionBorder.Height = Math.Abs(position.Y - _selectionStartPos.Value.Y);
        }
    }
}
