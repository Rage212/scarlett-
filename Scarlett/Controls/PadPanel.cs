using Scarlett.Models;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Numerics;
using Windows.Foundation;
using Windows.UI;

namespace Scarlett.Controls
{
    public enum PanelSide { Left, Right, Full }

    /// <summary>
    /// A sliding panel holding a title, optional extra content and a <see cref="PadList"/>.
    /// The shell keeps a stack of these; the top one receives controller input.
    /// </summary>
    public sealed class PadPanel : Grid
    {
        public PadList List { get; }
        public PanelSide Side { get; }
        private readonly TextBlock _title = new() { FontSize = 24, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2 };
        private readonly TextBlock _eyebrow = new() { FontSize = 13, Opacity = 0.65 };
        private readonly ContentPresenter _extra = new();
        private readonly StackPanel _head = new() { Spacing = 4, Margin = new Thickness(16, 0, 0, 20) };
        private readonly StackPanel _hints = new() { Orientation = Orientation.Horizontal, Spacing = 20, Margin = new Thickness(16, 12, 0, 0) };

        /// <summary>B pressed. Default: close this panel.</summary>
        public Action? Back { get; set; }
        /// <summary>Extra buttons for this panel (X, Y, LT, RT...). Return true if handled.</summary>
        public Func<PadButton, bool>? ExtraInput { get; set; }
        /// <summary>Inside Settings: drawn in the preview pane when the page has no list row of its own.</summary>
        public Func<UIElement>? Preview { get; set; }
        /// <summary>Inside Settings: button hints for this page instead of the defaults.</summary>
        public (string Glyph, string Label)[]? SettingsHints { get; set; }
        public event Action? Closed;
        public Action<bool>? FocusChanged { get; set; }
        public event Action? FocusRequested;
        public void RequestFocus() => FocusRequested?.Invoke();
        public void HideHead() => _head.Visibility = Visibility.Collapsed;

        private readonly bool _retro;
        private static Color RetroColor(uint rgb) => ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        private static SolidColorBrush RetroBrush(uint rgb) => new(RetroColor(rgb));
        private static LinearGradientBrush RetroSurface(bool light) => new()
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops = {
                new GradientStop { Offset = 0, Color = RetroColor(light ? 0xA5CB70u : 0x426C2Fu) },
                new GradientStop { Offset = .42, Color = RetroColor(light ? 0x91C15Cu : 0x315A25u) },
                new GradientStop { Offset = 1, Color = RetroColor(light ? 0x68983Fu : 0x203C1Bu) }
            }
        };

        private float HiddenOffset => Side switch { PanelSide.Left => -440, PanelSide.Right => 440, _ => 0 };

        public PadPanel(PanelSide side, string eyebrow, string title, double width = 400, bool settingsRows = false)
        {
            _retro = SettingsStore.Data.BladesLayout;
            List = new PadList(settingsRows);
            if (_retro) List.SetRetroStyle();
            Side = side;
            Background = Appearance.Brush(ThemeRole.Panel, 0xF5171A19);
            Padding = side == PanelSide.Full ? new Thickness(120, 56, 120, 32) : new Thickness(24, 40, 24, 28);
            if (_retro)
            {
                Background = RetroSurface(true);
                Padding = side == PanelSide.Full ? new Thickness(64, 28, 64, 20) : new Thickness(14, 22, 14, 18);
                _head.Margin = new Thickness(6, 0, 6, 12);
                _hints.Margin = new Thickness(6, 10, 6, 0);
                _hints.Spacing = 12;
                _title.Foreground = RetroBrush(0x203B15);
                _eyebrow.Foreground = RetroBrush(0x203B15);
                _title.FontWeight = FontWeights.SemiBold;
            }
            if (side != PanelSide.Full)
            {
                Width = width;
                HorizontalAlignment = side == PanelSide.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            }
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _eyebrow.Text = eyebrow;
            if (string.IsNullOrEmpty(eyebrow)) _eyebrow.Visibility = Visibility.Collapsed;
            _title.Text = title;
            _head.Children.Add(_eyebrow);
            _head.Children.Add(_title);
            Children.Add(_head);
            SetRow(_extra, 1);
            Children.Add(_extra);
            SetRow(List, 2);
            Children.Add(List);
            SetRow(_hints, 3);
            Children.Add(_hints);
            SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));

            Opacity = 0;
            Translation = new Vector3(HiddenOffset, side == PanelSide.Full ? 30 : 0, 0);
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
            TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(220) };
        }

        public string Title { get => _title.Text; set => _title.Text = value; }

        public UIElement? Extra { get => _extra.Content as UIElement; set => _extra.Content = value; }
        public FrameworkElement? Body { get; private set; }

        public void SetBody(FrameworkElement body)
        {
            Body = body;
            if (_retro)
            {
                // Custom bodies contain their own light text and controls.
                Background = RetroSurface(false);
                _title.Foreground = _eyebrow.Foreground = RetroBrush(0xFFFFFF);
                foreach (var child in _hints.Children)
                    if (child is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock label)
                        label.Foreground = RetroBrush(0xFFFFFF);
            }
            Children.Remove(List);
            SetRow(body, 2);
            Children.Add(body);
            _hints.HorizontalAlignment = HorizontalAlignment.Right;
        }

        public void SetListPreview(FrameworkElement preview)
        {
            var columns = new Grid { ColumnSpacing = 24 };
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            SetBody(columns);
            if (_retro)
            {
                Background = RetroSurface(true);
                _title.Foreground = _eyebrow.Foreground = RetroBrush(0x203B15);
            }
            columns.Children.Add(List);
            SetRow(List, 0);
            SetColumn(preview, 1);
            columns.Children.Add(preview);
        }

        public void Embed()
        {
            OpacityTransition = null;
            TranslationTransition = null;
            Padding = new Thickness(0);
            Background = null;
            _head.Visibility = Visibility.Collapsed;
            _hints.Visibility = Visibility.Collapsed;
            if (List.Visibility == Visibility.Collapsed)
            {
                RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
                RowDefinitions[2].Height = GridLength.Auto;
            }
            Show();
        }

        public void SetHints(params (string Glyph, string Label)[] hints)
        {
            _hints.Children.Clear();
            foreach (var (g, l) in hints)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                sp.Children.Add(Glyph(g));
                var label = new TextBlock { Text = l, FontSize = 13, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                if (_retro && Body == null) label.Foreground = RetroBrush(0x203B15);
                sp.Children.Add(label);
                _hints.Children.Add(sp);
            }
        }

        /// <summary>A white outline controller glyph (A, B, X, Y as circles; LB/RB/LT/RT as pills).</summary>
        public static FrameworkElement Glyph(string g)
        {
            bool round = g.Length == 1;
            var border = new Border
            {
                BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0xE6, 255, 255, 255)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(round ? 11 : 7),
                Height = 22,
                MinWidth = round ? 22 : 32,
                Padding = new Thickness(round ? 0 : 6, 0, round ? 0 : 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            border.Child = g == "≡"
                ? new FontIcon { Glyph = "", FontSize = 10 }
                : g == "⊞" ? new FontIcon { Glyph = "\uE9E9", FontSize = 11 } // Command Center (Segoe Fluent: Equalizer)
                : g == "⧉" ? new FontIcon { Glyph = "", FontSize = 10 }
                : new TextBlock { Text = g, FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight };
            if (SettingsStore.Data.BladesLayout && g is "A" or "B" or "X" or "Y")
            {
                uint tint = g switch { "A" => 0x79BD36u, "B" => 0xE2574Du, "X" => 0x55A9E6u, _ => 0xF2D24Fu };
                border.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                    GradientStops = {
                        new GradientStop { Offset = 0, Color = RetroColor(0xF2F5E8) },
                        new GradientStop { Offset = .35, Color = RetroColor(tint) },
                        new GradientStop { Offset = 1, Color = RetroColor(tint) }
                    }
                };
                border.BorderBrush = RetroBrush(0x3E4B38);
                if (border.Child is TextBlock letter) letter.Foreground = RetroBrush(0x182215);
            }
            return border;
        }

        public void Show()
        {
            Opacity = 1;
            Translation = Vector3.Zero;
            IsHitTestVisible = true;
        }

        public void Hide()
        {
            Opacity = 0;
            Translation = new Vector3(HiddenOffset, Side == PanelSide.Full ? 30 : 0, 0);
            IsHitTestVisible = false;
            Closed?.Invoke();
        }

        public bool Handle(PadButton b)
        {
            if (ExtraInput?.Invoke(b) == true) return true;
            if (b == PadButton.B) { if (Back != null) Back(); else return false; return true; }
            return List.Handle(b);
        }
    }
}
