using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Layout.Rendering;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Scarlett.Controls
{
    public enum PanelSide { Left, Right, Full }

    /// <summary>
    /// A sliding panel holding a title, optional extra content and a <see cref="PadList"/>.
    /// The shell keeps a stack of these; the top one receives controller input. Its side and width are its own; what is
    /// inside it is arranged from Scarlett Default's panel layout (Themes/scarlett.default/layouts/panel.json, drawn by
    /// <see cref="PanelArrangement"/>).
    /// </summary>
    public sealed class PadPanel : Grid
    {
        public PadList List { get; }
        public PanelSide Side { get; }
        private readonly TextBlock _title = new() { FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.Bold, TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2 };
        private readonly TextBlock _eyebrow = new() { FontSize = TypeRamp.BodySmall, Opacity = 0.65 };
        private readonly ContentPresenter _extra = new();
        private readonly StackPanel _head = new() { Spacing = 4 };
        private readonly StackPanel _hints = new() { Orientation = Orientation.Horizontal, Spacing = 20 };
        /// <summary>The hints as last drawn: each one's glyph and the text beside it.</summary>
        private readonly List<(string Glyph, TextBlock Label)> _hintsDrawn = new();
        /// <summary>The panel layout this panel was drawn from: the rows it resizes and the place a body takes.</summary>
        private readonly PanelArrangement.Drawing _layout;

        /// <summary>B pressed. Default: close this panel.</summary>
        public Action? Back { get; set; }
        /// <summary>Extra buttons for this panel (X, Y, LT, RT...). Return true if handled.</summary>
        public Func<PadButton, bool>? ExtraInput { get; set; }
        /// <summary>Inside Settings: drawn in the preview pane when the page has no list row of its own.</summary>
        public Func<UIElement>? Preview { get; set; }
        /// <summary>Inside Settings: button hints for this page instead of the defaults.</summary>
        public (string Glyph, string Label)[]? SettingsHints { get; set; }
        /// <summary>
        /// Inside Settings, for a page whose body draws its own focus (a category page with a body of its own): called
        /// with true when the page gets the controller focus, false when the sidebar takes it.
        /// </summary>
        public Action<bool>? FocusChanged { get; set; }
        /// <summary>The body was touched: the host should give this page the controller focus (see <see cref="RequestFocus"/>).</summary>
        public event Action? FocusRequested;
        public event Action? Closed;

        /// <summary>How solid a panel is over a screen.</summary>
        private const byte Ground = 0xF5;
        private readonly SolidColorBrush _ground = new(Palette.Alpha(Palette.Surface, Ground));

        private float HiddenOffset => Side switch { PanelSide.Left => -440, PanelSide.Right => 440, _ => 0 };

        public PadPanel(PanelSide side, string eyebrow, string title, double width = 400, bool settingsRows = false)
        {
            List = new PadList(settingsRows);
            Side = side;
            Background = LiquidGlass.Frost(_ground);
            Padding = side == PanelSide.Full ? new Thickness(120, 56, 120, 32) : new Thickness(24, 40, 24, 28);
            if (side != PanelSide.Full)
            {
                Width = width;
                HorizontalAlignment = side == PanelSide.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            }

            Eyebrow = eyebrow;
            _title.Text = title;
            _head.Children.Add(_eyebrow);
            _head.Children.Add(_title);
            // The title, the extra content, the list and the hints, where the panel layout puts them.
            _layout = PanelArrangement.Arrange(this, _head, _extra, List, _hints);
            SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));

            Opacity = 0;
            Translation = new Vector3(HiddenOffset, side == PanelSide.Full ? 30 : 0, 0);
            OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            TranslationTransition = new Vector3Transition { Duration = Motion.Normal };
        }

        public string Title { get => _title.Text; set => _title.Text = value; }
        /// <summary>The small line over the title.</summary>
        public string Eyebrow
        {
            get => _eyebrow.Text;
            set
            {
                _eyebrow.Text = value;
                _eyebrow.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        public UIElement? Extra { get => _extra.Content as UIElement; set => _extra.Content = value; }
        public FrameworkElement? Body { get; private set; }

        /// <summary>The panel's body instead of its list, in the list's place; a second call replaces the body set before.</summary>
        public void SetBody(FrameworkElement body)
        {
            if (Body != null) Children.Remove(Body);
            Body = body;
            Children.Remove(List);
            PanelArrangement.Place(body, _layout.Frame.ListNode.Placement);
            Children.Add(body);
            _hints.HorizontalAlignment = HorizontalAlignment.Right;
        }

        /// <summary>A body of its own was touched: ask the host (Settings) to move the controller focus to this page.</summary>
        public void RequestFocus() => FocusRequested?.Invoke();

        /// <param name="list">The list's width against the preview's 1: more for rows with a slider.</param>
        public void SetListPreview(FrameworkElement preview, double list = 1.15)
        {
            var columns = new Grid { ColumnSpacing = 24 };
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(list, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            SetBody(columns);
            columns.Children.Add(List);
            SetRow(List, 0);
            SetColumn(preview, 1);
            columns.Children.Add(preview);
        }

        /// <summary>Leave the eyebrow and title out (a body that draws its own head, like Settings).</summary>
        public void HideHead() => _head.Visibility = Visibility.Collapsed;

        /// <summary>
        /// Over another panel (<paramref name="over"/>), a solid ground in place of the slightly see-through one, which let
        /// the text of the panel under it show between the rows. A panel with a ground of its own (Settings, the Enhanced
        /// sleep guide's shade) or none (a page inside Settings) keeps what it has.
        /// </summary>
        public void CoverPanelUnder(bool over)
        {
            if (ReferenceEquals(Background, _ground)) _ground.Color = Palette.Alpha(Palette.Surface, over ? (byte)0xFF : Ground);
        }

        public void Embed()
        {
            OpacityTransition = null;
            TranslationTransition = null;
            Padding = new Thickness(0);
            Background = null;
            _head.Visibility = Visibility.Collapsed;
            _hints.Visibility = Visibility.Collapsed;
            // With its list hidden, the extra content gets the room the list had.
            if (List.Visibility == Visibility.Collapsed)
            {
                RowDefinitions[_layout.Frame.ExtraRow].Height = new GridLength(1, GridUnitType.Star);
                RowDefinitions[_layout.Frame.ListRow].Height = GridLength.Auto;
            }
            Show();
        }

        /// <summary>
        /// The button hints. Pages set them on every press, mostly to what they already say: the same buttons keep their
        /// glyphs and only a changed label is written. Drawn again when the buttons differ (the glyphs follow the pad's faces
        /// by themselves: <see cref="ButtonGlyph"/>); a panel never outlives the colours it was drawn in (a theme rebuilds the shell).
        /// </summary>
        public void SetHints(params (string Glyph, string Label)[] hints)
        {
            bool same = hints.Length == _hintsDrawn.Count;
            for (int i = 0; same && i < hints.Length; i++) same = hints[i].Glyph == _hintsDrawn[i].Glyph;
            if (same)
            {
                for (int i = 0; i < hints.Length; i++)
                    if (_hintsDrawn[i].Label.Text != hints[i].Label) _hintsDrawn[i].Label.Text = hints[i].Label;
                return;
            }
            _hintsDrawn.Clear();
            _hints.Children.Clear();
            foreach (var (g, l) in hints)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                sp.Children.Add(Glyph(g));
                var label = new TextBlock { Text = l, FontSize = TypeRamp.BodySmall, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(label);
                // With a mouse there is otherwise nothing to click to leave a full-screen panel such as Settings, which covers
                // the shade a click outside a side panel closes it with. Back is there for touch too.
                _hints.Children.Add(HintChip.Make(sp, g, PressHint, touch: IsBackGlyph(g)));
                _hintsDrawn.Add((g, label));
            }
        }

        /// <summary>A hint for B, alone or as one of its keys ("← / B", "A / B").</summary>
        internal static bool IsBackGlyph(string glyph)
        {
            foreach (var part in glyph.Split('/'))
                if (part.Trim() == "B") return true;
            return false;
        }

        /// <summary>A click on a hint: as that button on the panel stack, this panel's own use of it first (Settings goes back a page).</summary>
        private void PressHint(PadButton button)
        {
            if (!Handle(button) && button is PadButton.B or PadButton.Menu or PadButton.View) Back?.Invoke();
        }

        /// <summary>
        /// A white outline button glyph: a controller's (A, B, X, Y as circles; LB/RB/LT/RT as pills), the PlayStation pad's own
        /// faces while one is used, or the keyboard's key (see <see cref="PadFace"/>). It follows them where it stands.
        /// </summary>
        /// <param name="ink">Another colour than the usual white; <paramref name="dark"/>: a dark one, on a light button.</param>
        public static FrameworkElement Glyph(string g, Brush? ink = null, bool dark = false) => ButtonGlyph.Make(new Border
        {
            BorderBrush = ink ?? new SolidColorBrush(Palette.LightAt(Theming.Opacity.Glyph)),
            BorderThickness = new Thickness(1.5),
            Height = 22,
            VerticalAlignment = VerticalAlignment.Center,
        }, g, (ring, button) =>
        {
            bool round = button.Length == 1;
            ring.CornerRadius = round ? Shape.PillCorner(22) : Shape.CornerSmall;
            ring.MinWidth = round ? 22 : 32;
            ring.Padding = new Thickness(round ? 0 : 6, 0, round ? 0 : 6, 0);
            ring.Child = PlayStationGlyphs.Face(button, dark: dark) ?? PlayStationGlyphs.Symbol(button) ?? button switch
            {
                "≡" => new FontIcon { Glyph = "", FontSize = TypeRamp.Caption },
                "⊞" => new FontIcon { Glyph = "\uE9E9", FontSize = TypeRamp.Caption }, // Command Center (Segoe Fluent: Equalizer)
                "⧉" => new FontIcon { Glyph = "", FontSize = TypeRamp.Caption },
                _ => Letters(button, ink),
            };
        }, ink);

        private static TextBlock Letters(string text, Brush? ink)
        {
            var letters = ButtonGlyph.Letters(text);
            if (ink != null) letters.Foreground = ink;
            return letters;
        }

        public void Show()
        {
            List.ResumeIcons();
            Opacity = 1;
            Translation = Vector3.Zero;
            IsHitTestVisible = true;
        }

        public void Hide()
        {
            Opacity = 0;
            Translation = new Vector3(HiddenOffset, Side == PanelSide.Full ? 30 : 0, 0);
            IsHitTestVisible = false;
            List.CancelIcons();
            Closed?.Invoke();
        }

        public bool Handle(PadButton b)
        {
            // A row picked up to be moved has every press until it is put down (B puts it back: PadList.RowHeld).
            if (List.RowHeld)
            {
                List.Handle(b);
                return true;
            }
            if (ExtraInput?.Invoke(b) == true) return true;
            if (b == PadButton.B) { if (Back != null) Back(); else return false; return true; }
            return List.Handle(b);
        }
    }
}
