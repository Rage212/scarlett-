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

namespace Scarlett.Controls
{
    /// <summary>One row of a <see cref="PadList"/>.</summary>
    public sealed class PadRow
    {
        public string Label { get; init; } = "";
        public string? Detail { get; init; }
        public string? Glyph { get; init; }
        public bool OpensPage { get; init; }
        public string? PreviewDetail { get; init; }
        public Func<UIElement>? Preview { get; init; }
        /// <summary>Current value shown on the right (re-read on every refresh).</summary>
        public Func<string>? Value { get; init; }
        /// <summary>A pressed.</summary>
        public Action? Invoke { get; init; }
        /// <summary>For a slider-like setting: where its value sits between its ends (0–1), drawn as a bar beside it.</summary>
        public Func<double>? Fraction { get; init; }
        /// <summary>Left/right pressed (-1/+1), e.g. to cycle a setting.</summary>
        public Action<int>? Adjust { get; init; }
        /// <summary>A non-selectable section heading.</summary>
        public bool Header { get; init; }
        public bool Enabled { get; init; } = true;

        public static PadRow Section(string label) => new() { Label = label, Header = true };
    }

    /// <summary>
    /// A controller-driven vertical list: a highlight glides between rows, A invokes,
    /// left/right adjusts values. Used by every panel (options, system, settings, pickers).
    /// </summary>
    public sealed class PadList : Grid
    {
        private const double RowHeight = 52, HeaderHeight = 44;

        private readonly ScrollViewer _scroll = new()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        private readonly Grid _content = new();
        private readonly Border _highlight = new()
        {
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0x26, 255, 255, 255)),
            BorderBrush = Appearance.Brush(ThemeRole.Focus, 0xFFFFFFFF),
            BorderThickness = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Top,
            Height = RowHeight,
            IsHitTestVisible = false,
        };
        private readonly StackPanel _rows = new();
        private readonly bool _settingsRows;
        private bool _editingValue;
        private bool _retro;
        private static SolidColorBrush RetroInk => new(ColorHelper.FromArgb(255, 28, 41, 39));
        private static SolidColorBrush RetroEdge => new(ColorHelper.FromArgb(140, 57, 76, 72));
        private static LinearGradientBrush RetroRow() => new()
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops = {
                new GradientStop { Offset = 0, Color = ColorHelper.FromArgb(80, 255, 255, 255) },
                new GradientStop { Offset = .52, Color = ColorHelper.FromArgb(35, 255, 255, 255) },
                new GradientStop { Offset = 1, Color = ColorHelper.FromArgb(28, 0, 0, 0) }
            }
        };

        internal void SetRetroStyle()
        {
            if (_retro) return;
            _retro = true;
            _rows.Spacing = 2;
            ItemHeight = 44;
            _highlight.CornerRadius = new CornerRadius(4);
            _highlight.Background = new SolidColorBrush(ColorHelper.FromArgb(70, 255, 255, 255));
            _highlight.BorderBrush = RetroEdge;
            var rows = _items.ToArray();
            SetRows(rows, Math.Max(0, Index));
        }
        private readonly List<PadRow> _items = new();
        private readonly List<TextBlock?> _values = new();
        private readonly Dictionary<int, (Border Fill, Border Knob)> _bars = new();
        private readonly List<FrameworkElement> _rowElements = new();

        public int Index { get; private set; } = -1;
        public double ItemHeight { get; set; } = RowHeight;
        public int Count => _items.Count;
        public PadRow? Current => Index >= 0 && Index < _items.Count ? _items[Index] : null;
        public double ScrollOffset => _scroll.VerticalOffset;
        public event Action? Updated;
        public event Action? RowTapped;

        public PadList(bool settingsRows = false)
        {
            _settingsRows = settingsRows;
            _rows.Spacing = settingsRows ? 4 : 0;
            _highlight.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };
            if (!settingsRows) _content.Children.Add(_highlight);
            _content.Children.Add(_rows);
            if (settingsRows) _content.Children.Add(_highlight);
            _scroll.Content = _content;
            Children.Add(_scroll);
            _rows.SizeChanged += (_, _) => PlaceHighlight(false);
        }

        public void SetHighlight(bool focused, bool rail = false)
        {
            _highlight.Opacity = focused || rail ? 1 : 0;
            _highlight.BorderThickness = focused ? new Thickness(2) : new Thickness(2, 0, 0, 0);
            _highlight.BorderBrush = _retro ? RetroEdge : Appearance.Brush(ThemeRole.Focus,
                focused && !_editingValue ? 0xFFFFFFFF : 0xFF73BD83);
        }

        internal void SetValueEditing(bool editing)
        {
            if (_editingValue == editing) return;
            _editingValue = editing;
            RefreshValues();
        }

        public void RestoreScroll(double offset)
        {
            UpdateLayout();
            _scroll.ChangeView(null, offset, null, true);
        }

        internal void Select(int index)
        {
            if (index >= 0 && index < _items.Count && !_items[index].Header && _items[index].Enabled)
                Move(index, animate: true);
        }

        public void SetRows(IEnumerable<PadRow> rows, int focus = 0)
        {
            _items.Clear();
            _values.Clear();
            _bars.Clear();
            _rowElements.Clear();
            _rows.Children.Clear();
            foreach (var r in rows) Add(r);
            Index = -1;
            int next = NextSelectable(Math.Max(0, focus) - 1, +1);
            if (next < 0) next = NextSelectable(-1, +1);
            if (!Move(next, animate: false))
            {
                _highlight.Visibility = Visibility.Collapsed;
                Updated?.Invoke();
            }
        }

        private void Add(PadRow r)
        {
            _items.Add(r);
            FrameworkElement el;
            TextBlock? value = null;
            if (r.Header)
            {
                el = new TextBlock
                {
                    Text = r.Label,
                    Foreground = _retro ? RetroInk : Appearance.Brush(ThemeRole.Text, 0xFFFFFFFF),
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Opacity = 0.6,
                    Height = _settingsRows ? 34 : HeaderHeight,
                    Padding = new Thickness(16, _settingsRows ? 12 : 18, 16, 0),
                };
            }
            else
            {
                bool showDetail = r.Detail != null && (!_settingsRows || !r.Enabled);
                var grid = new Grid
                {
                    Height = showDetail ? ItemHeight + 18 : ItemHeight,
                    Padding = new Thickness(16, 0, 16, 0),
                    ColumnSpacing = 14,
                    Background = new SolidColorBrush(Colors.Transparent),
                    Opacity = r.Enabled ? 1 : 0.4,
                };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (r.Glyph != null)
                    grid.Children.Add(new FontIcon { Glyph = r.Glyph, FontSize = 18, Foreground = _retro ? RetroInk : Appearance.Brush(ThemeRole.Text, 0xFFFFFFFF), VerticalAlignment = VerticalAlignment.Center });
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
                text.Children.Add(new TextBlock { Text = r.Label, Foreground = _retro ? RetroInk : Appearance.Brush(ThemeRole.Text, 0xFFFFFFFF), FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                if (showDetail)
                    text.Children.Add(new TextBlock { Text = r.Detail, Foreground = _retro ? RetroInk : Appearance.Brush(ThemeRole.Text, 0xFFFFFFFF), FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis });
                SetColumn(text, 1);
                grid.Children.Add(text);
                if (r.Value != null || r.Adjust != null || r.OpensPage)
                {
                    value = new TextBlock { FontSize = 15, Opacity = 0.8, Foreground = _retro ? RetroInk : Appearance.Brush(ThemeRole.Text, 0xFFFFFFFF), VerticalAlignment = VerticalAlignment.Center };
                    FrameworkElement right = value;
                    if (r.Fraction != null)
                    {
                        var bar = new Grid { Width = 140, Height = 14, VerticalAlignment = VerticalAlignment.Center };
                        bar.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(ColorHelper.FromArgb(0x40, 0xFF, 0xFF, 0xFF)) });
                        var fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                        var knob = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Left };
                        bar.Children.Add(fill);
                        bar.Children.Add(knob);
                        _bars[_items.Count - 1] = (fill, knob);
                        value.MinWidth = 110;
                        value.TextAlignment = TextAlignment.Right;
                        right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Children = { bar, value } };
                    }
                    SetColumn(right, 2);
                    grid.Children.Add(right);
                }
                int index = _items.Count - 1;
                grid.Tapped += (_, _) =>
                {
                    if (!r.Enabled) return;
                    bool alreadySelected = Index == index;
                    Move(index, true);
                    RowTapped?.Invoke();
                    if (alreadySelected) InvokeCurrent();
                };
                el = _retro ? new Border { Background = RetroRow(), BorderBrush = RetroEdge, BorderThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(4), Child = grid }
                    : _settingsRows
                    ? new Border
                    {
                        Background = Appearance.Brush(ThemeRole.Card, 0xFF1D211E),
                        CornerRadius = new CornerRadius(8),
                        Child = grid,
                    }
                    : grid;
            }
            _values.Add(value);
            _rowElements.Add(el);
            _rows.Children.Add(el);
            UpdateValue(_items.Count - 1);
        }

        public void RefreshValues()
        {
            for (int i = 0; i < _items.Count; i++) UpdateValue(i);
            Updated?.Invoke();
        }

        private void UpdateValue(int i)
        {
            if (_bars.TryGetValue(i, out var b) && _items[i].Fraction is { } f)
                SliderMotion.To(b.Fill, 140 * Math.Clamp(f(), 0, 1), w =>
                {
                    b.Fill.Width = w;
                    b.Knob.Margin = new Thickness(Math.Clamp(w - 7, 0, 126), 0, 0, 0);
                });
            if (_values[i] is TextBlock tb)
            {
                var v = _items[i].Value?.Invoke() ?? "";
                bool showArrows = _items[i].Adjust != null && (!_settingsRows || (_editingValue && i == Index));
                tb.Text = showArrows ? "‹  " + v + "  ›"
                    : _items[i].OpensPage ? (string.IsNullOrEmpty(v) ? "›" : v + "  ›") : v;
            }
        }

        /// <summary>Handle a controller press. Returns false if the list didn't use it.</summary>
        public bool Handle(PadButton b)
        {
            switch (b)
            {
                case PadButton.Up: return Move(NextSelectable(Index, -1), true);
                case PadButton.Down: return Move(NextSelectable(Index, +1), true);
                case PadButton.Left when Current?.Adjust != null: return Step(-1);
                case PadButton.Right when Current?.Adjust != null: return Step(+1);
                case PadButton.A: InvokeCurrent(); return true;
            }
            return false;
        }

        /// <summary>Left / right on an adjustable row; at either end the value knocks against it instead.</summary>
        private bool Step(int dir)
        {
            var row = Current!;
            string? before = row.Value?.Invoke();
            double? fBefore = row.Fraction?.Invoke();
            row.Adjust!(dir);
            RefreshValues();
            bool stuck = row.Fraction != null
                ? row.Fraction() is var fa && Math.Abs(fa - fBefore!.Value) < 0.0001 && (dir < 0 ? fa <= 0.001 : fa >= 0.999)
                : row.Value != null && before == row.Value();
            if (stuck)
            {
                var target = _bars.TryGetValue(Index, out var b) ? (UIElement)b.Fill.Parent : _values[Index];
                if (target != null) SliderMotion.Bump(target, dir);
            }
            else UiSound.Play(ElementSoundKind.Focus);
            return true;
        }

        private void InvokeCurrent()
        {
            var r = Current;
            if (r == null || !r.Enabled) return;
            UiSound.Play(ElementSoundKind.Invoke);
            if (r.Invoke != null) r.Invoke();
            else r.Adjust?.Invoke(+1);
            RefreshValues();
        }

        private int NextSelectable(int from, int dir)
        {
            for (int i = from + dir; i >= 0 && i < _items.Count; i += dir)
                if (!_items[i].Header && _items[i].Enabled) return i;
            return -1;
        }

        private bool Move(int i, bool animate)
        {
            if (i < 0 || i == Index) return false;
            Index = i;
            _highlight.Visibility = Visibility.Visible;
            if (animate) UiSound.Play(ElementSoundKind.Focus);
            PlaceHighlight(animate);
            Updated?.Invoke();
            return true;
        }

        private void PlaceHighlight(bool animate)
        {
            if (Index < 0 || Index >= _rowElements.Count) return;
            var el = _rowElements[Index];
            if (el.ActualHeight <= 0) return; // re-placed from SizeChanged once laid out
            double y;
            try { y = el.TransformToVisual(_rows).TransformPoint(new Point(0, 0)).Y; }
            catch { return; } // not in the visual tree yet
            _highlight.Height = el.ActualHeight;
            _highlight.Translation = new Vector3(0, (float)y, 0);
            el.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = animate, VerticalAlignmentRatio = 0.5 });
        }
    }
}
