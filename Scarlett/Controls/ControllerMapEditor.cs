using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// Settings → Controller: the device picture in the middle and a label for every button down both sides, each
    /// connected to its button (left: LT, LB, left stick click, D-pad, left back paddle; right: RT, RB, A B X Y, right
    /// stick click, right back paddle). A label shows the button's primary function and, where the device has the
    /// secondary layer, its secondary function under it. A B X Y and the D-pad are one label each. Above: the map being
    /// edited and the state of the secondary layer; below: one entry for the triggers and reset.
    /// The control only shows and navigates; what A, X and Y do is up to the page (the events below). Everything it
    /// reads comes from <see cref="ControllerMap"/>, and it refreshes itself when that changes.
    /// </summary>
    internal sealed class ControllerMapEditor : Grid
    {
        /// <summary>A label: one button, or a group of four edited together (A B X Y, the D-pad).</summary>
        internal sealed record Label(string Name, IReadOnlyList<GamepadInputId> Buttons, bool Left)
        {
            public bool IsGroup => Buttons.Count > 1;
            public GamepadInputId First => Buttons[0];
        }

        public static readonly GamepadInputId[] FaceButtons = { GamepadInputId.A, GamepadInputId.B, GamepadInputId.X, GamepadInputId.Y };
        public static readonly GamepadInputId[] DPadButtons = { GamepadInputId.DPadUp, GamepadInputId.DPadDown, GamepadInputId.DPadLeft, GamepadInputId.DPadRight };

        /// <summary>The labels of each side, top to bottom; the back paddles only where the device has them.</summary>
        public static (List<Label> Left, List<Label> Right) Labels()
        {
            static Label One(GamepadInputId id, bool left) => new(ControllerMap.ButtonLabel(id), new[] { id }, left);
            var left = new List<Label>
            {
                One(GamepadInputId.LT, true), One(GamepadInputId.LB, true), One(GamepadInputId.LS, true),
                new(L10n.Get("DPad"), DPadButtons, true),
            };
            var right = new List<Label>
            {
                One(GamepadInputId.RT, false), One(GamepadInputId.RB, false),
                new("A B X Y", FaceButtons, false), One(GamepadInputId.RS, false),
            };
            if (ControllerMapArt.PaddlesExist)
            {
                left.Add(One(GamepadInputId.BackLeft, true));
                right.Add(One(GamepadInputId.BackRight, false));
            }
            return (left, right);
        }

        // The app's row card colours (PadList, SettingsHub).
        private static readonly SolidColorBrush CardBrush = new(ColorHelper.FromArgb(255, 29, 33, 30));
        private static readonly SolidColorBrush FocusedBrush = new(ColorHelper.FromArgb(255, 58, 63, 59));
        private static readonly SolidColorBrush ChipBrush = new(ColorHelper.FromArgb(0x14, 255, 255, 255));
        private static readonly SolidColorBrush ChipBorder = new(ColorHelper.FromArgb(0x60, 255, 255, 255));
        private static readonly SolidColorBrush Transparent = new(Colors.Transparent);
        private static readonly SolidColorBrush White = new(Colors.White);
        private static readonly Color Accent = ControllerMapPreview.Accent;

        /// <summary>Below this height per label, a label puts its name and primary function on one line.</summary>
        private const double RoomyLabel = 74;
        /// <summary>Below this width the picture is left out and the labels become a two-column list.</summary>
        private const double PictureMinWidth = 640;

        private sealed class Card
        {
            public required Label Label;
            public required Border Box;
            public required Grid Content;
            public required TextBlock Name, Primary, Secondary;
            public required FrameworkElement SecondaryLine;
        }

        private readonly List<Label> _left, _right;
        private readonly List<Card> _cards = new();
        private int _side, _row;
        private bool _onBottom, _active = true, _compact, _wide = true;

        // ── Head ──
        private readonly TextBlock _mapTitle = new()
        {
            FontSize = 14, FontWeight = FontWeights.SemiBold, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _layerText = new()
        {
            FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly StackPanel _layer;

        // ── Body ──
        private readonly Grid _main = new() { ColumnSpacing = 20 };
        private readonly ColumnDefinition _leftColumn = new() { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150, MaxWidth = 250 };
        private readonly ColumnDefinition _pictureColumn = new() { Width = new GridLength(1.8, GridUnitType.Star) };
        private readonly ColumnDefinition _rightColumn = new() { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150, MaxWidth = 250 };
        private readonly Grid _leftLabels = new() { RowSpacing = 8 };
        private readonly Grid _rightLabels = new() { RowSpacing = 8 };
        private readonly Viewbox _picture = new() { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        private readonly Canvas _lines = new() { IsHitTestVisible = false };
        /// <summary>Lines to the buttons on the back: under the picture, so they disappear behind the device.</summary>
        private readonly Canvas _backLines = new() { IsHitTestVisible = false };
        private ControllerMapArt? _art;
        private bool _linesDirty = true;
        private (double, double, double, double, bool) _linesDrawnFor;

        // ── Foot ──
        private readonly Border _bottom;
        private readonly TextBlock _bottomTitle = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _bottomValue = new()
        {
            FontSize = 13.5, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        /// <summary>The foot's row: the triggers entry, and beside it the gyro aiming entry where the page adds one.</summary>
        private readonly Grid _footRow = new() { ColumnSpacing = 12 };
        private readonly ColumnDefinition _gyroColumn = new() { Width = new GridLength(0) };
        // ── Gyro aiming entry (ShowGyro) ──
        private Border? _gyro;
        private TextBlock? _gyroValue;
        private Func<string>? _gyroValueOf;
        private Action? _gyroInvoked;
        /// <summary>On the foot, the gyro aiming entry (right) has the focus rather than the triggers entry (left).</summary>
        private bool _onGyro;

        /// <summary>A pressed (or a tap) on a label: open its menu.</summary>
        public event Action<Label>? Invoked;
        /// <summary>A pressed (or a tap) on the triggers and reset entry.</summary>
        public event Action? BottomInvoked;
        /// <summary>Y pressed (or the map chip tapped): choose the map to edit.</summary>
        public event Action? MapRequested;
        /// <summary>X pressed on a label: reset its button(s) to default.</summary>
        public event Action<Label>? ResetRequested;
        /// <summary>The focus moved (the page updates its hints).</summary>
        public event Action? FocusMoved;
        /// <summary>The control was touched: the host should give it the controller focus first.</summary>
        public Action? Touched { get; set; }
        /// <summary>The line under the triggers and reset entry's title (re-read on every refresh).</summary>
        public Func<string>? BottomValue { get; set; }

        public string BottomTitle { get => _bottomTitle.Text; set => _bottomTitle.Text = value; }
        /// <summary>The focused label (null on the triggers and reset entry).</summary>
        public Label? Current => _onBottom ? null : Side.Count == 0 ? null : Side[Math.Clamp(_row, 0, Side.Count - 1)];
        public bool OnBottom => _onBottom;

        private List<Label> Side => _side == 0 ? _left : _right;

        public ControllerMapEditor()
        {
            (_left, _right) = Labels();
            RowSpacing = 14;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ── Head: the map being edited (Y), the secondary layer's state ──
            var head = new Grid { ColumnSpacing = 16 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var chip = new Border
            {
                CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), BorderBrush = ChipBorder, Background = ChipBrush,
                Padding = new Thickness(8, 5, 14, 5), VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children =
                    {
                        PadPanel.Glyph("Y"),
                        new TextBlock { Text = L10n.Get("Editing"), FontSize = 13, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center },
                        _mapTitle,
                        new FontIcon { Glyph = "", FontSize = 10, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            chip.Tapped += (_, e) =>
            {
                e.Handled = true;
                Touched?.Invoke();
                MapRequested?.Invoke();
            };
            head.Children.Add(chip);
            _layer = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Children = { PaddleIcon(), _layerText },
            };
            SetColumn(_layer, 1);
            head.Children.Add(_layer);
            Children.Add(head);

            // ── Body: labels | picture | labels, with the connector lines over the gaps ──
            _main.ColumnDefinitions.Add(_leftColumn);
            _main.ColumnDefinitions.Add(_pictureColumn);
            _main.ColumnDefinitions.Add(_rightColumn);
            SetColumnSpan(_backLines, 3);
            _main.Children.Add(_backLines);
            SetColumn(_picture, 1);
            _main.Children.Add(_picture);
            SetColumnSpan(_lines, 3);
            _main.Children.Add(_lines);
            SetColumn(_rightLabels, 2);
            _main.Children.Add(_leftLabels);
            _main.Children.Add(_rightLabels);
            AddCards(_leftLabels, _left);
            AddCards(_rightLabels, _right);
            SetRow(_main, 1);
            Children.Add(_main);

            // ── Foot: triggers and reset ──
            var foot = new Grid { ColumnSpacing = 14 };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foot.Children.Add(new FontIcon { Glyph = "", FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
            SetColumn(_bottomTitle, 1);
            foot.Children.Add(_bottomTitle);
            SetColumn(_bottomValue, 2);
            foot.Children.Add(_bottomValue);
            var chevron = new TextBlock { Text = "›", FontSize = 16, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
            SetColumn(chevron, 3);
            foot.Children.Add(chevron);
            _bottom = new Border
            {
                Background = CardBrush, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = Transparent,
                Padding = new Thickness(16, 9, 16, 9), Child = foot,
            };
            _bottom.Tapped += (_, e) =>
            {
                e.Handled = true;
                Touched?.Invoke();
                _onBottom = true;
                _onGyro = false;
                Moved(sound: false);
                BottomInvoked?.Invoke();
            };
            _footRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _footRow.ColumnDefinitions.Add(_gyroColumn);
            _footRow.Children.Add(_bottom);
            SetRow(_footRow, 2);
            Children.Add(_footRow);

            _main.SizeChanged += (_, _) => Fit();
            Loaded += (_, _) =>
            {
                // Loaded can come again before Unloaded when the page is moved: never subscribe twice.
                ControllerMap.Changed -= OnMapChanged;
                ControllerMap.Changed += OnMapChanged;
                LayoutUpdated -= OnLayoutUpdated;
                LayoutUpdated += OnLayoutUpdated;
                Refresh();
            };
            Unloaded += (_, _) =>
            {
                ControllerMap.Changed -= OnMapChanged;
                LayoutUpdated -= OnLayoutUpdated;
            };
            Refresh();
        }

        /// <summary>
        /// Add the gyro aiming entry beside the triggers entry (the page does, where the device has a gyroscope): its
        /// title, the line under it (re-read on every refresh) and what A or a tap on it does. ← and → move between the two.
        /// </summary>
        public void ShowGyro(string title, Func<string> value, Action invoked)
        {
            _gyroValueOf = value;
            _gyroInvoked = invoked;
            if (_gyro != null) { Refresh(); return; }
            var foot = new Grid { ColumnSpacing = 14 };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foot.Children.Add(new FontIcon { Glyph = "\uE7AD", FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
            var name = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            SetColumn(name, 1);
            foot.Children.Add(name);
            _gyroValue = new TextBlock
            {
                FontSize = 13.5, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            SetColumn(_gyroValue, 2);
            foot.Children.Add(_gyroValue);
            var chevron = new TextBlock { Text = "›", FontSize = 16, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
            SetColumn(chevron, 3);
            foot.Children.Add(chevron);
            _gyro = new Border
            {
                Background = CardBrush, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = Transparent,
                Padding = new Thickness(16, 9, 16, 9), Child = foot,
            };
            _gyro.Tapped += (_, e) =>
            {
                e.Handled = true;
                Touched?.Invoke();
                _onBottom = _onGyro = true;
                Moved(sound: false);
                _gyroInvoked?.Invoke();
            };
            SetColumn(_gyro, 1);
            _footRow.Children.Add(_gyro);
            _gyroColumn.Width = new GridLength(1, GridUnitType.Star);
            Refresh();
        }

        /// <summary>The gyro aiming entry is shown (the hints then offer ←→ on the foot).</summary>
        public bool HasGyro => _gyro != null;

        // ── Input ───────────────────────────────────────────────────────

        /// <summary>
        /// ↑↓ within a side (↓ past the last label: the triggers entry), ←→ to the other side at the same height, A opens,
        /// X resets, Y chooses the map. Returns false for what it leaves to the host: B, and ← at the left edge (back to
        /// the Settings sidebar).
        /// </summary>
        public bool Handle(PadButton button)
        {
            switch (button)
            {
                case PadButton.Up:
                    if (_onBottom)
                    {
                        if (_onGyro) _side = 1;
                        _onBottom = _onGyro = false;
                        _row = Side.Count - 1;
                    }
                    else if (_row > 0) _row--;
                    else return true;
                    Moved();
                    return true;
                case PadButton.Down:
                    if (_onBottom) return true;
                    if (_row < Side.Count - 1) _row++;
                    else
                    {
                        _onBottom = true;
                        // From the right-hand labels, down lands on the gyro entry below them.
                        _onGyro = _gyro != null && _side == 1;
                    }
                    Moved();
                    return true;
                case PadButton.Left:
                    if (_onBottom && _onGyro) { _onGyro = false; Moved(); return true; }
                    if (_onBottom || _side == 0) return false;
                    Switch(0);
                    return true;
                case PadButton.Right:
                    if (_onBottom && _gyro != null && !_onGyro) { _onGyro = true; Moved(); return true; }
                    if (!_onBottom && _side == 0) Switch(1);
                    return true;
                case PadButton.A:
                    UiSound.Play(ElementSoundKind.Invoke);
                    if (_onBottom && _onGyro) _gyroInvoked?.Invoke();
                    else if (_onBottom) BottomInvoked?.Invoke();
                    else if (Current is { } label) Invoked?.Invoke(label);
                    return true;
                case PadButton.X:
                    if (Current is { } reset) ResetRequested?.Invoke(reset);
                    return true;
                case PadButton.Y:
                    UiSound.Play(ElementSoundKind.Invoke);
                    MapRequested?.Invoke();
                    return true;
            }
            return false;
        }

        private void Switch(int side)
        {
            _side = side;
            _row = Math.Min(_row, Side.Count - 1);
            Moved();
        }

        /// <summary>Show the focus ring (this page has the controller focus) or hide it (the Settings sidebar has it).</summary>
        public void SetActive(bool active)
        {
            _active = active;
            PaintFocus();
        }

        // ── Drawing ─────────────────────────────────────────────────────

        private void AddCards(Grid column, List<Label> labels)
        {
            for (int i = 0; i < labels.Count; i++)
            {
                column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                var card = MakeCard(labels[i]);
                SetRow(card.Box, i);
                column.Children.Add(card.Box);
                _cards.Add(card);
            }
        }

        private Card MakeCard(Label label)
        {
            var name = new TextBlock
            {
                Text = label.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Opacity = 0.7,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            var primary = new TextBlock { FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
            var secondary = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
            // The secondary function hangs under the primary with the elbow settings rows use for a dependent row.
            var secondaryLine = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children =
                {
                    new Border
                    {
                        Width = 9, Height = 9, Margin = new Thickness(2, -5, 0, 0), VerticalAlignment = VerticalAlignment.Top,
                        BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x60, 255, 255, 255)),
                        BorderThickness = new Thickness(1.5, 0, 0, 1.5), CornerRadius = new CornerRadius(0, 0, 0, 4),
                    },
                    secondary,
                },
            };
            var content = new Grid { ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < 3; r++) content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(name);
            content.Children.Add(primary);
            content.Children.Add(secondaryLine);
            var box = new Border
            {
                Background = CardBrush, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = Transparent,
                Padding = new Thickness(12, 6, 12, 7), VerticalAlignment = VerticalAlignment.Center, Child = content,
            };
            var card = new Card { Label = label, Box = box, Content = content, Name = name, Primary = primary, Secondary = secondary, SecondaryLine = secondaryLine };
            box.Tapped += (_, e) =>
            {
                e.Handled = true;
                Touched?.Invoke();
                _onBottom = false;
                _side = label.Left ? 0 : 1;
                _row = Side.IndexOf(label);
                Moved(sound: false);
                UiSound.Play(ElementSoundKind.Invoke);
                Invoked?.Invoke(label);
            };
            PlaceParts(card);
            return card;
        }

        /// <summary>Roomy: name, primary, secondary on three lines. Compact: name and primary share the first line.</summary>
        private void PlaceParts(Card card)
        {
            SetRow(card.Name, 0); SetColumn(card.Name, 0); SetColumnSpan(card.Name, _compact ? 1 : 2);
            SetRow(card.Primary, _compact ? 0 : 1); SetColumn(card.Primary, _compact ? 1 : 0); SetColumnSpan(card.Primary, _compact ? 1 : 2);
            SetRow(card.SecondaryLine, _compact ? 1 : 2); SetColumn(card.SecondaryLine, 0); SetColumnSpan(card.SecondaryLine, 2);
            card.Box.Padding = _compact ? new Thickness(10, 4, 10, 5) : new Thickness(12, 6, 12, 7);
        }

        /// <summary>Shrink before anything clips: compact labels when they get short, no picture when it gets narrow.</summary>
        private void Fit()
        {
            int rows = Math.Max(_left.Count, _right.Count);
            if (rows == 0 || _main.ActualHeight <= 0) return;
            double perLabel = (_main.ActualHeight - 8 * (rows - 1)) / rows;
            bool compact = perLabel < RoomyLabel;
            bool wide = ActualWidth >= PictureMinWidth;
            if (compact != _compact)
            {
                _compact = compact;
                _leftLabels.RowSpacing = _rightLabels.RowSpacing = compact ? 5 : 8;
                foreach (var card in _cards) PlaceParts(card);
            }
            if (wide != _wide)
            {
                // Too narrow for the picture (the in-game menu on a small screen): the labels as a two-column list.
                _wide = wide;
                _pictureColumn.Width = wide ? new GridLength(1.8, GridUnitType.Star) : new GridLength(0);
                _leftColumn.MaxWidth = _rightColumn.MaxWidth = wide ? 250 : double.PositiveInfinity;
                _picture.Visibility = _lines.Visibility = _backLines.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            }
            _linesDirty = true;
        }

        /// <summary>Re-read everything from the mapping: header, labels, picture, triggers entry.</summary>
        public void Refresh()
        {
            var map = ControllerMap.Editing;
            _mapTitle.Text = ControllerMap.MapTitle(map);
            if (!ControllerMap.SecondaryLayerAvailable) _layer.Visibility = Visibility.Collapsed;
            else
            {
                _layer.Visibility = Visibility.Visible;
                var paddles = ControllerMap.SecondaryPaddles;
                _layerText.Text = paddles.Count switch
                {
                    0 => L10n.Get("SetABackPaddleToSecondaryFunction"),
                    1 => L10n.Format("SecondaryFunctionHold0", ControllerMap.ButtonLabel(paddles[0])),
                    _ => L10n.Get("SecondaryFunctionHoldEither"),
                };
                _layer.Opacity = paddles.Count == 0 ? 0.5 : 0.9;
            }
            foreach (var card in _cards) FillCard(card, map);
            _bottomValue.Text = BottomValue?.Invoke() ?? "";
            if (_gyroValue != null) _gyroValue.Text = _gyroValueOf?.Invoke() ?? "";
            DrawArt();
            PaintFocus();
        }

        private static void FillCard(Card card, Game? map)
        {
            var label = card.Label;
            var (primary, primaryChanged) = PrimarySummary(label, map);
            PaintText(card.Primary, primary, primaryChanged ? 1 : 0.5, primaryChanged);
            bool secondary = ControllerMap.SecondaryLayerAvailable && !label.Buttons.Any(SecondaryLayerPaddle);
            card.SecondaryLine.Visibility = secondary ? Visibility.Visible : Visibility.Collapsed;
            if (!secondary) return;
            var (text, changed) = SecondarySummary(label);
            // While no paddle has the role, secondary functions are kept but do nothing: greyed.
            bool live = ControllerMap.SecondaryLayerActive;
            PaintText(card.Secondary, text, !live ? 0.35 : changed ? 0.95 : 0.5, changed && live);
        }

        private static bool SecondaryLayerPaddle(GamepadInputId id) => ControllerMap.GroupOf(id) == ButtonGroup.BackPaddles;

        private static void PaintText(TextBlock text, string value, double opacity, bool strong)
        {
            text.Text = value;
            text.Opacity = opacity;
            text.FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal;
        }

        /// <summary>
        /// A label's primary line: "Default" (quiet) or the function; a group: "Default", the one change ("A: B"), or
        /// "2 changed". Changed = the button doesn't do its default in this map.
        /// </summary>
        public static (string Text, bool Changed) PrimarySummary(Label label, Game? map)
        {
            if (!label.IsGroup)
            {
                var id = label.First;
                if (!ControllerMap.Changeable(id)) return (L10n.Get("SetInYourDeviceSoftware"), false);
                var p = ControllerMap.GetPrimary(map, id);
                if (p.IsDefault) return (SecondaryLayerPaddle(id) ? L10n.Get("Nothing") : L10n.Get("Default"), false);
                return (ControllerMap.PrimaryText(map, id), true);
            }
            var changed = label.Buttons.Where(id => !ControllerMap.GetPrimary(map, id).IsDefault).ToList();
            return changed.Count switch
            {
                0 => (L10n.Get("Default"), false),
                1 => (L10n.Format("Button0Does1", ControllerMap.ButtonLabel(changed[0]), ControllerMap.PrimaryText(map, changed[0])), true),
                _ => (L10n.Format("0Changed", changed.Count), true),
            };
        }

        /// <summary>A label's secondary line: "Nothing" (quiet) or the function; a group: "Nothing", the one ("A: Task View"), or "2 set".</summary>
        public static (string Text, bool Changed) SecondarySummary(Label label)
        {
            if (!label.IsGroup)
                return ControllerMap.HasSecondary(label.First) ? (ControllerMap.SecondaryText(label.First), true) : (L10n.Get("Nothing"), false);
            var set = label.Buttons.Where(ControllerMap.HasSecondary).ToList();
            return set.Count switch
            {
                0 => (L10n.Get("Nothing"), false),
                1 => (L10n.Format("Button0Does1", ControllerMap.ButtonLabel(set[0]), ControllerMap.SecondaryText(set[0])), true),
                _ => (L10n.Format("0Set", set.Count), true),
            };
        }

        private void DrawArt()
        {
            var selected = Current?.Buttons.ToHashSet() ?? new HashSet<GamepadInputId>();
            _art = ControllerMapArt.Create(selected, ControllerMapArt.MappedButtons(ControllerMap.Editing), ControllerMapArt.PaddlesExist,
                () => { if (IsLoaded) Refresh(); });
            _picture.Child = _art.Element;
            _linesDirty = true;
        }

        private void PaintFocus()
        {
            foreach (var card in _cards)
            {
                bool focused = card.Label == Current;
                card.Box.Background = focused ? FocusedBrush : CardBrush;
                card.Box.BorderBrush = focused && _active ? White : Transparent;
            }
            _bottom.Background = _onBottom && !_onGyro ? FocusedBrush : CardBrush;
            _bottom.BorderBrush = _onBottom && !_onGyro && _active ? White : Transparent;
            if (_gyro != null)
            {
                _gyro.Background = _onBottom && _onGyro ? FocusedBrush : CardBrush;
                _gyro.BorderBrush = _onBottom && _onGyro && _active ? White : Transparent;
            }
            _linesDirty = true;
        }

        private void Moved(bool sound = true)
        {
            if (sound) UiSound.Play(ElementSoundKind.Focus);
            DrawArt();
            PaintFocus();
            FocusMoved?.Invoke();
        }

        private void OnMapChanged()
        {
            // Settings can be saved off the UI thread.
            if (DispatcherQueue.HasThreadAccess) Refresh();
            else DispatcherQueue.TryEnqueue(Refresh);
        }

        // ── Connector lines ─────────────────────────────────────────────

        private void OnLayoutUpdated(object? sender, object e)
        {
            var size = (_main.ActualWidth, _main.ActualHeight, _picture.ActualWidth, _picture.ActualHeight, _compact);
            if (!_linesDirty && size == _linesDrawnFor) return;
            _linesDrawnFor = size;
            _linesDirty = false;
            DrawLines();
        }

        /// <summary>From each label's inner edge a short level stub, then straight to its button, ending in a dot.</summary>
        private void DrawLines()
        {
            _lines.Children.Clear();
            _backLines.Children.Clear();
            if (!_wide || _art == null || _picture.ActualWidth <= 0) return;
            foreach (var card in _cards)
            {
                var label = card.Label;
                var points = label.Buttons.Where(_art.Anchors.ContainsKey).Select(id => _art.Anchors[id]).ToList();
                if (points.Count == 0 || card.Box.ActualWidth <= 0) continue;
                // A group's line goes to the middle of its four buttons.
                var target = new Point(points.Average(p => p.X), points.Average(p => p.Y));
                Point at;
                Rect box;
                try
                {
                    at = _art.Element.TransformToVisual(_lines).TransformPoint(target);
                    box = card.Box.TransformToVisual(_lines).TransformBounds(new Rect(0, 0, card.Box.ActualWidth, card.Box.ActualHeight));
                }
                catch { continue; } // not laid out yet
                bool focused = label == Current;
                var brush = new SolidColorBrush(focused ? Accent : ColorHelper.FromArgb(0x50, 255, 255, 255));
                double startX = label.Left ? box.Right : box.Left, y = box.Top + box.Height / 2;
                double stubX = startX + (label.Left ? 14 : -14);
                // A button on the back: the line goes under the picture and ends out of sight, with no dot.
                bool behind = label.Buttons.All(ControllerMapArt.IsBehind);
                (behind ? _backLines : _lines).Children.Add(new Polyline
                {
                    Points = new PointCollection { new Point(startX, y), new Point(stubX, y), at },
                    Stroke = brush, StrokeThickness = focused ? 2 : 1.2, StrokeLineJoin = PenLineJoin.Round,
                });
                if (behind) continue;
                double r = focused ? 4 : 2.5;
                var dot = new Ellipse { Width = r * 2, Height = r * 2, Fill = brush };
                Canvas.SetLeft(dot, at.X - r);
                Canvas.SetTop(dot, at.Y - r);
                _lines.Children.Add(dot);
            }
        }

        /// <summary>A small back paddle (Scarlett's own mark, as on the picture) for the secondary layer's state.</summary>
        private static FrameworkElement PaddleIcon() => new Border
        {
            Width = 7, Height = 15, CornerRadius = new CornerRadius(3.5), BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(Accent), VerticalAlignment = VerticalAlignment.Center,
        };
    }
}
