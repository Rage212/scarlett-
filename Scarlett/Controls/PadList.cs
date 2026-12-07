using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Numerics;
using Windows.Foundation;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// One row of a <see cref="PadList"/>. The basic shape (<see cref="Value"/>, <see cref="Invoke"/>, <see cref="Adjust"/>)
    /// works in every list. The settings metadata below (switch, picker, stepper, fact, dependencies, extra action) is
    /// optional and only changes how a settings list (<c>settingsRows: true</c>) draws and drives the row; a row without
    /// it behaves exactly as before.
    /// </summary>
    public sealed class PadRow
    {
        private readonly Func<string>? _value;
        private readonly Action<int>? _adjust;

        public string Label { get; init; } = "";
        public string? Detail { get; init; }
        public string? Glyph { get; init; }
        public bool OpensPage { get; init; }
        public string? PreviewDetail { get; init; }
        public Func<UIElement>? Preview { get; init; }
        /// <summary>Current value shown on the right (re-read on every refresh). Switches and pickers fill it themselves when not given.</summary>
        public Func<string>? Value { get => _value ?? DerivedValue(); init => _value = value; }
        /// <summary>A pressed.</summary>
        public Action? Invoke { get; init; }
        /// <summary>For a slider-like setting: where its value sits between its ends (0–1), drawn as a bar beside it.</summary>
        public Func<double>? Fraction { get; init; }
        /// <summary>Left/right pressed (-1/+1), e.g. to cycle a setting. Pickers fill it themselves (stepping round) when not given.</summary>
        public Action<int>? Adjust { get => _adjust ?? DerivedAdjust(); init => _adjust = value; }
        /// <summary>A non-selectable section heading.</summary>
        public bool Header { get; init; }
        public bool Enabled { get; init; } = true;

        // ── Settings metadata ─────────────────────────────────────────

        /// <summary>A switch: whether it is on now. A (or a tap on the switch) flips it at once through <see cref="Adjust"/>.</summary>
        public Func<bool>? IsOn { get; init; }
        /// <summary>A picker: the option labels, in order. With <see cref="Selected"/> and <see cref="Choose"/>.</summary>
        public IReadOnlyList<string>? Options { get; init; }
        /// <summary>A picker: the index of the current option.</summary>
        public Func<int>? Selected { get; init; }
        /// <summary>A picker: apply the option at this index (only called when it differs from the current one, or <see cref="ChooseAgain"/> says so).</summary>
        public Action<int>? Choose { get; init; }
        /// <summary>A picker: the preview of one option, built without applying it (null: fall back to <see cref="Preview"/>).</summary>
        public Func<int, UIElement?>? PreviewOption { get; init; }
        /// <summary>
        /// A picker that is always a choice list: never the two-way segment, A (or a tap) opens its options page, and
        /// ←/→ never change it. For choices that are slow or costly to apply (each one an admin prompt), where stepping
        /// through the options would apply every one on the way. <see cref="Selected"/> may be outside the options
        /// (something not in the list is current): then none is ticked.
        /// </summary>
        public bool ChoiceList { get; init; }
        /// <summary>
        /// A picker: whether choosing the option that is already current still calls <see cref="Choose"/> (null: never).
        /// For a choice that can be applied again to finish what it means (hand the device to the app that has it, and
        /// so turn off the others running beside it).
        /// </summary>
        public Func<int, bool>? ChooseAgain { get; init; }
        /// <summary>A numeric range (<see cref="Value"/> + <see cref="Adjust"/>): drawn as ‹ value › with touch arrows; A edits it with ←/→.</summary>
        public bool Stepper { get; init; }
        /// <summary>Read-only information: never focused in a settings list, drawn as label and value without row chrome.</summary>
        public bool Fact { get; init; }
        /// <summary>Non-null when the row can't work now: drawn dimmed with this reason under its label, and not focusable.</summary>
        public Func<string?>? Blocked { get; init; }
        /// <summary>A quiet line under the label while non-null ("Used when Enhanced sleep is on"); the row stays changeable.</summary>
        public Func<string?>? Note { get; init; }
        /// <summary>Drawn indented under the row before it (a dependent of that row).</summary>
        public bool Indent { get; init; }
        /// <summary>The label of an extra action on Y (and a touch button under the preview); null = none right now.</summary>
        public Func<string?>? ExtraLabel { get; init; }
        /// <summary>The extra action itself (see <see cref="ExtraLabel"/>).</summary>
        public Action? ExtraAction { get; init; }

        public bool IsSwitch => IsOn != null;
        public bool IsPicker => Options is { Count: > 0 } && Selected != null && Choose != null;
        /// <summary>The current option of a picker, kept inside the list (a <see cref="ChoiceList"/> may have none: -1).</summary>
        public int SelectedIndex
        {
            get
            {
                if (!IsPicker) return -1;
                int selected = Selected!();
                if (ChoiceList && (selected < 0 || selected >= Options!.Count)) return -1;
                return Math.Clamp(selected, 0, Options!.Count - 1);
            }
        }

        /// <summary>Whether focus can land on this row (settings lists also skip facts and blocked rows).</summary>
        internal bool Selectable(bool settingsList) =>
            !Header && Enabled && (!settingsList || (!Fact && Blocked?.Invoke() == null));

        private Func<string>? DerivedValue() =>
            IsOn is { } on ? () => L10n.Get(on() ? "On" : "Off")
            : IsPicker ? () => (SelectedIndex is var selected && selected >= 0 ? Options![selected] : "")
            : null;

        private Action<int>? DerivedAdjust() =>
            IsPicker && !ChoiceList ? dir => Choose!((SelectedIndex + (dir < 0 ? Options!.Count - 1 : 1)) % Options!.Count) : null;

        public static PadRow Section(string label) => new() { Label = label, Header = true };
    }

    /// <summary>
    /// A controller-driven vertical list: a highlight glides between rows, A invokes,
    /// left/right adjusts values. Used by every panel (options, system, settings, pickers).
    /// </summary>
    public sealed class PadList : Grid
    {
        private const double RowHeight = 52, HeaderHeight = 44, IndentWidth = 30;
        private static readonly Color Accent = ControllerMapPreview.Accent, AccentDark = ControllerMapPreview.AccentDark;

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
            BorderBrush = new SolidColorBrush(Colors.White),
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

        private bool _showFocusedDetail;
        private readonly List<PadRow> _items = new();
        private readonly List<TextBlock?> _values = new();
        private readonly List<SettingsParts?> _parts = new();
        private readonly Dictionary<int, (Border Fill, Border Knob)> _bars = new();
        private readonly List<FrameworkElement> _rowElements = new();
        /// <summary>Rows of a plain list that have a description line: the row (its height follows the line) and the line.</summary>
        private readonly List<(Grid Row, TextBlock Text)?> _plainDetails = new();

        /// <summary>The pieces of a settings row that change with its state.</summary>
        private sealed class SettingsParts
        {
            public required FrameworkElement Card;
            public TextBlock? Detail;
            public FrameworkElement? NoteLine;
            public TextBlock? NoteText;
            public TextBlock? SwitchText;
            public Border? Track, Knob;
            public (Border Box, TextBlock Text)[]? Segments;
        }

        public int Index { get; private set; } = -1;
        public double ItemHeight { get; set; } = RowHeight;
        public int Count => _items.Count;
        public PadRow? Current => Index >= 0 && Index < _items.Count ? _items[Index] : null;
        public double ScrollOffset => _scroll.VerticalOffset;
        public event Action? Updated;
        public event Action? RowTapped;
        /// <summary>Settings lists: a picker with three or more options (or a choice list) was chosen (A or a tap); the host opens its choice list.</summary>
        public event Action<PadRow>? ChoicesRequested;
        /// <summary>A tap on a row acts at once instead of selecting it first (choice lists).</summary>
        public bool TapInvokes { get; set; }

        /// <summary>
        /// Plain lists (the settings rail): a row's description line only shows on the focused row. Off: on every row,
        /// as before. Set before <see cref="SetRows"/>.
        /// </summary>
        public bool DetailOnlyWhenFocused { get; set; }
        /// <summary>Plain lists: the height of a row while its description line shows (null: <see cref="ItemHeight"/> + 18, as before).</summary>
        public double? DetailItemHeight { get; set; }

        /// <summary>Settings lists: the focused row shows its description under its label.</summary>
        public bool ShowFocusedDetail
        {
            get => _showFocusedDetail;
            set
            {
                if (_showFocusedDetail == value) return;
                _showFocusedDetail = value;
                for (int i = 0; i < _items.Count; i++) UpdateDetail(i);
            }
        }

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
            _highlight.BorderBrush = _retro ? RetroEdge : new SolidColorBrush(focused && !_editingValue
                ? Colors.White : ColorHelper.FromArgb(255, 115, 189, 131));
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
            if (index >= 0 && index < _items.Count && Selectable(index))
                Move(index, animate: true);
        }

        public void SetRows(IEnumerable<PadRow> rows, int focus = 0)
        {
            _items.Clear();
            _values.Clear();
            _parts.Clear();
            _bars.Clear();
            _rowElements.Clear();
            _plainDetails.Clear();
            _rows.Children.Clear();
            // No focus while the rows are built, so none of them draws as focused (description lines) before Move.
            Index = -1;
            foreach (var r in rows) Add(r);
            int next = NextSelectable(Math.Max(0, focus) - 1, +1);
            if (next < 0) next = NextSelectable(-1, +1);
            if (!Move(next, animate: false))
            {
                _highlight.Visibility = Visibility.Collapsed;
                Updated?.Invoke();
            }
        }

        private bool Selectable(int i) => _items[i].Selectable(_settingsRows);

        private void Add(PadRow r)
        {
            _items.Add(r);
            if (_settingsRows && !r.Header)
            {
                AddSettingsRow(r);
                return;
            }
            FrameworkElement el;
            TextBlock? value = null;
            if (r.Header)
            {
                el = new TextBlock
                {
                    Text = r.Label,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Opacity = 0.6,
                    Height = _settingsRows ? 34 : HeaderHeight,
                    Padding = new Thickness(16, _settingsRows ? 12 : 18, 16, 0),
                };
            }
            else
            {
                bool showDetail = r.Detail != null;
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
                    grid.Children.Add(new FontIcon { Glyph = r.Glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
                text.Children.Add(new TextBlock { Text = r.Label, FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                if (showDetail)
                {
                    var detail = new TextBlock { Text = r.Detail, FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
                    text.Children.Add(detail);
                    _plainDetails.Add((grid, detail));
                }
                else _plainDetails.Add(null);
                SetColumn(text, 1);
                grid.Children.Add(text);
                if (r.Value != null || r.Adjust != null || r.OpensPage)
                {
                    value = new TextBlock { FontSize = 15, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                    var right = WithFraction(r, value);
                    SetColumn(right, 2);
                    grid.Children.Add(right);
                }
                int index = _items.Count - 1;
                grid.Tapped += (_, _) => RowTap(index);
                el = grid;
            }
            if (r.Header) _plainDetails.Add(null);
            _values.Add(value);
            _parts.Add(null);
            _rowElements.Add(el);
            if (_retro && !_settingsRows && !r.Header) el = new Border { Background = RetroRow(), CornerRadius = new CornerRadius(4), Child = el };
            _rows.Children.Add(el);
            UpdateValue(_items.Count - 1);
            UpdateDetail(_items.Count - 1);
        }

        /// <summary>The value, with the slider bar beside it when the row has a <see cref="PadRow.Fraction"/>.</summary>
        private FrameworkElement WithFraction(PadRow r, TextBlock value)
        {
            if (r.Fraction == null) return value;
            var bar = new Grid { Width = 140, Height = 14, VerticalAlignment = VerticalAlignment.Center };
            bar.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(ColorHelper.FromArgb(0x40, 0xFF, 0xFF, 0xFF)) });
            var fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            var knob = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Left };
            bar.Children.Add(fill);
            bar.Children.Add(knob);
            _bars[_items.Count - 1] = (fill, knob);
            value.MinWidth = 110;
            value.TextAlignment = TextAlignment.Right;
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Children = { bar, value } };
        }

        /// <summary>A row of a settings list: a card whose right side follows the row's kind (switch, segments, picker, stepper, fact or plain value).</summary>
        private void AddSettingsRow(PadRow r)
        {
            int index = _items.Count - 1;
            TextBlock? value = null;
            var grid = new Grid
            {
                MinHeight = ItemHeight,
                Padding = new Thickness(16, 6, 16, 6),
                ColumnSpacing = 14,
                Background = new SolidColorBrush(Colors.Transparent),
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (r.Glyph != null)
                grid.Children.Add(new FontIcon { Glyph = r.Glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center, Opacity = r.Fact ? 0.7 : 1 });

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            text.Children.Add(new TextBlock
            {
                Text = r.Label, FontSize = 16, FontWeight = r.Fact ? FontWeights.Normal : FontWeights.SemiBold,
                TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var parts = new SettingsParts { Card = grid };
            string? detail = r.Detail ?? r.PreviewDetail;
            if (detail != null && detail != r.Label)
            {
                parts.Detail = new TextBlock { Text = detail, FontSize = 12.5, Opacity = 0.7, TextWrapping = TextWrapping.WrapWholeWords };
                text.Children.Add(parts.Detail);
            }
            if (r.Note != null || r.Blocked != null)
            {
                parts.NoteText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.WrapWholeWords, VerticalAlignment = VerticalAlignment.Center };
                parts.NoteLine = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6, Opacity = 0.7,
                    Children = { new FontIcon { Glyph = "", FontSize = 11, VerticalAlignment = VerticalAlignment.Center }, parts.NoteText },
                };
                text.Children.Add(parts.NoteLine);
            }
            SetColumn(text, 1);
            grid.Children.Add(text);

            FrameworkElement? right = null;
            if (r.Fact)
            {
                if (r.Value != null)
                    right = value = new TextBlock
                    {
                        FontSize = 15, Opacity = 0.8, MaxWidth = 300, TextAlignment = TextAlignment.Right,
                        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                    };
            }
            else if (r.IsSwitch && r.Invoke == null)
            {
                parts.SwitchText = new TextBlock { FontSize = 14, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                parts.Knob = new Border
                {
                    Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Margin = new Thickness(3, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(140) },
                };
                parts.Track = new Border { Width = 44, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1.5), Child = parts.Knob };
                right = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Colors.Transparent),
                    Children = { parts.SwitchText, parts.Track },
                };
                OnControlTap(right, index, () => { UiSound.Play(ElementSoundKind.Invoke); r.Adjust?.Invoke(+1); RefreshValues(); });
            }
            else if (r.IsPicker && r.Invoke == null && r.Options!.Count == 2 && !r.ChoiceList)
            {
                var segments = new StackPanel { Orientation = Orientation.Horizontal };
                parts.Segments = new (Border, TextBlock)[2];
                for (int option = 0; option < 2; option++)
                {
                    int chosen = option;
                    var label = new TextBlock { Text = r.Options[option], FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                    var box = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 3, 12, 4), Child = label, Background = new SolidColorBrush(Colors.Transparent) };
                    parts.Segments[option] = (box, label);
                    segments.Children.Add(box);
                    OnControlTap(box, index, () =>
                    {
                        if (chosen == r.SelectedIndex) return;
                        UiSound.Play(ElementSoundKind.Invoke);
                        r.Choose!(chosen);
                        RefreshValues();
                    });
                }
                right = new Border
                {
                    CornerRadius = new CornerRadius(14), Padding = new Thickness(2), BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x50, 255, 255, 255)),
                    VerticalAlignment = VerticalAlignment.Center, Child = segments,
                };
            }
            else if (r.IsPicker && r.Invoke == null)
            {
                value = new TextBlock { FontSize = 15, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                right = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Colors.Transparent),
                    Children = { value, new FontIcon { Glyph = "", FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center } },
                };
                OnControlTap(right, index, () => OpenChoices(r));
            }
            else if (r.Stepper && r.Adjust != null && r.Invoke == null)
            {
                value = new TextBlock { FontSize = 15, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, MinWidth = 44 };
                var down = StepArrow("");
                var up = StepArrow("");
                OnControlTap(down, index, () => Step(-1));
                OnControlTap(up, index, () => Step(+1));
                right = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
                    Children = { down, WithFraction(r, value), up },
                };
            }
            else if (r.Value != null || r.Adjust != null || r.OpensPage)
            {
                value = new TextBlock { FontSize = 15, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                right = WithFraction(r, value);
            }
            if (right != null)
            {
                SetColumn(right, 2);
                grid.Children.Add(right);
            }
            grid.Tapped += (_, _) => RowTap(index);

            var card = new Border
            {
                Background = r.Fact ? null : _retro ? RetroRow() : Appearance.Brush(ThemeRole.Card, 0xFF1D211E),
                CornerRadius = new CornerRadius(_retro ? 4 : 8),
                Child = grid,
            };
            parts.Card = card;
            FrameworkElement el = card;
            if (r.Indent)
            {
                card.Margin = new Thickness(IndentWidth, 0, 0, 0);
                var wrap = new Grid();
                // A short elbow from the row above into this one.
                wrap.Children.Add(new Border
                {
                    Width = 12, Height = 30, Margin = new Thickness(14, -4, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x40, 255, 255, 255)),
                    BorderThickness = new Thickness(1.5, 0, 0, 1.5), CornerRadius = new CornerRadius(0, 0, 0, 6),
                });
                wrap.Children.Add(card);
                el = wrap;
            }
            _values.Add(value);
            _parts.Add(parts);
            _plainDetails.Add(null);
            _rowElements.Add(card);
            _rows.Children.Add(el);
            UpdateValue(index);
        }

        private static Border StepArrow(string glyph) => new()
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15),
            BorderThickness = new Thickness(1.2),
            BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x70, 255, 255, 255)),
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = glyph, FontSize = 11 },
        };

        /// <summary>A tap on a row's own control (switch, segment, arrow, picker) selects the row and acts at once.</summary>
        private void OnControlTap(UIElement control, int index, Action act) => control.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (index >= _items.Count || !Selectable(index)) return;
            Move(index, true);
            RowTapped?.Invoke();
            act();
        };

        private void RowTap(int index)
        {
            if (index >= _items.Count || !Selectable(index)) return;
            bool alreadySelected = Index == index;
            Move(index, true);
            RowTapped?.Invoke();
            if (alreadySelected || TapInvokes) InvokeCurrent();
        }

        private void OpenChoices(PadRow r)
        {
            UiSound.Play(ElementSoundKind.Invoke);
            if (ChoicesRequested != null) ChoicesRequested(r);
            else { r.Adjust?.Invoke(+1); RefreshValues(); }
        }

        public void RefreshValues()
        {
            for (int i = 0; i < _items.Count; i++) UpdateValue(i);
            // A row that just became blocked can't keep the focus.
            if (_settingsRows && Index >= 0 && !Selectable(Index))
            {
                int next = NextSelectable(Index, +1);
                if (next < 0) next = NextSelectable(Index, -1);
                if (next >= 0) Move(next, false);
                else { Index = -1; _highlight.Visibility = Visibility.Collapsed; }
            }
            Updated?.Invoke();
        }

        private void UpdateValue(int i)
        {
            var row = _items[i];
            if (_bars.TryGetValue(i, out var b) && row.Fraction is { } f)
                SliderMotion.To(b.Fill, 140 * Math.Clamp(f(), 0, 1), w =>
                {
                    b.Fill.Width = w;
                    b.Knob.Margin = new Thickness(Math.Clamp(w - 7, 0, 126), 0, 0, 0);
                });
            if (_values[i] is TextBlock tb)
            {
                var v = row.Value?.Invoke() ?? "";
                if (_parts[i] != null && (row.Fact || row.Stepper || row.IsPicker)) tb.Text = v;
                else
                {
                    bool showArrows = row.Adjust != null && (!_settingsRows || (_editingValue && i == Index));
                    tb.Text = showArrows ? "‹  " + v + "  ›"
                        : row.OpensPage ? (string.IsNullOrEmpty(v) ? "›" : v + "  ›") : v;
                }
            }
            if (_parts[i] is not { } parts) return;

            string? blocked = row.Blocked?.Invoke();
            parts.Card.Opacity = !row.Enabled || blocked != null ? 0.45 : 1;
            if (parts.NoteLine != null)
            {
                string? note = blocked ?? row.Note?.Invoke();
                parts.NoteText!.Text = note ?? "";
                parts.NoteLine.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
            }
            UpdateDetail(i);
            if (parts.Track != null)
            {
                bool on = row.IsOn!();
                parts.SwitchText!.Text = L10n.Get(on ? "On" : "Off");
                parts.Track.Background = new SolidColorBrush(on ? Accent : Colors.Transparent);
                parts.Track.BorderBrush = new SolidColorBrush(on ? Accent : ColorHelper.FromArgb(0x99, 255, 255, 255));
                parts.Knob!.Background = new SolidColorBrush(on ? AccentDark : Colors.White);
                parts.Knob.Translation = new Vector3(on ? 20 : 0, 0, 0);
            }
            if (parts.Segments != null)
            {
                int selected = row.SelectedIndex;
                for (int s = 0; s < parts.Segments.Length; s++)
                {
                    var (box, label) = parts.Segments[s];
                    box.Background = new SolidColorBrush(s == selected ? Accent : Colors.Transparent);
                    label.Foreground = new SolidColorBrush(s == selected ? AccentDark : ColorHelper.FromArgb(0xCC, 255, 255, 255));
                }
            }
        }

        /// <summary>Plain lists: change a row's description line (only rows built with a <see cref="PadRow.Detail"/> have one).</summary>
        internal void SetDetail(int i, string? text)
        {
            if (i < 0 || i >= _plainDetails.Count || _plainDetails[i] is not { } plain || plain.Text.Text == (text ?? "")) return;
            plain.Text.Text = text ?? "";
            UpdateDetail(i);
        }

        /// <summary>A settings row's description: always on facts and disabled rows, otherwise only on the focused row.</summary>
        private void UpdateDetail(int i)
        {
            if (i >= 0 && i < _plainDetails.Count && _plainDetails[i] is { } plain)
            {
                // An empty line is dropped only where the list sets its own row heights (the rail); elsewhere as before.
                bool shown = (plain.Text.Text.Length > 0 || DetailItemHeight == null) && (!DetailOnlyWhenFocused || i == Index);
                plain.Text.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                plain.Row.Height = shown ? DetailItemHeight ?? ItemHeight + 18 : ItemHeight;
                return;
            }
            if (i < 0 || i >= _parts.Count || _parts[i]?.Detail is not { } detail) return;
            var row = _items[i];
            bool show = row.Fact || !row.Enabled || (_showFocusedDetail && i == Index);
            detail.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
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
            if (r == null || !Selectable(Index)) return;
            if (_settingsRows && r.Invoke == null)
            {
                // Steppers change with ←/→ (or their arrows), and a long picker (or a choice list) opens its choice list.
                if (r.Stepper) return;
                if (r.IsPicker && (r.Options!.Count > 2 || r.ChoiceList)) { OpenChoices(r); return; }
            }
            UiSound.Play(ElementSoundKind.Invoke);
            if (r.Invoke != null) r.Invoke();
            else r.Adjust?.Invoke(+1);
            RefreshValues();
        }

        private int NextSelectable(int from, int dir)
        {
            for (int i = from + dir; i >= 0 && i < _items.Count; i += dir)
                if (Selectable(i)) return i;
            return -1;
        }

        private bool Move(int i, bool animate)
        {
            if (i < 0 || i == Index) return false;
            int before = Index;
            Index = i;
            _highlight.Visibility = Visibility.Visible;
            if (animate) UiSound.Play(ElementSoundKind.Focus);
            if (_showFocusedDetail || DetailOnlyWhenFocused)
            {
                // The description under the focused row changes its height: lay out first, then place the highlight.
                UpdateDetail(before);
                UpdateDetail(i);
                _rows.UpdateLayout();
            }
            PlaceHighlight(animate);
            Updated?.Invoke();
            return true;
        }

        private void PlaceHighlight(bool animate)
        {
            if (Index < 0 || Index >= _rowElements.Count) return;
            var el = _rowElements[Index];
            if (el.ActualHeight <= 0) return; // re-placed from SizeChanged once laid out
            Point at;
            try { at = el.TransformToVisual(_rows).TransformPoint(new Point(0, 0)); }
            catch { return; } // not in the visual tree yet
            _highlight.Height = el.ActualHeight;
            _highlight.Margin = new Thickness(at.X, 0, 0, 0);
            _highlight.Translation = new Vector3(0, (float)at.Y, 0);
            el.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = animate, VerticalAlignmentRatio = 0.5 });
        }
    }
}
