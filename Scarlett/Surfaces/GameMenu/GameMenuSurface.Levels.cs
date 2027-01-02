using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using static Scarlett.Surfaces.GameMenuState;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The brightness and volume sliders: one narrow column, brightness over volume, down the left of Quick access's card,
    /// over a game and over Home, and of the in-game menu's page, on every tab. The menu's cursor goes to them as to
    /// anything else, left of the menu's left-hand column; A holds the one it is on, up and down then change the level,
    /// and A or B lets go, as with a slider tile. A finger or the mouse drags them, and a tap on the volume's icon mutes.
    /// They are the device's own levels, one for everything: nothing here is kept per game. What shows and where the
    /// cursor is on them is <see cref="LevelSliders"/>'s.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        // Until the menu has read its state once, a device with a screen of its own is taken to report its brightness. What
        // it last showed holds from one opening to the next.
        private readonly LevelSliders _levels = new(LevelSliders.For(DeviceProfile.IsLivingRoom, brightness: true));
        private readonly List<LevelView> _levelViews = new();
        /// <summary>The sliders' column in the menu showing now; the frame makes it (NewLevelHost), FillLevels fills it.</summary>
        private Border? _levelHost;
        /// <summary>The board is being edited where there is no room for the column beside the edit panel.</summary>
        private bool _levelsAside;
        private LevelDrag? _levelDrag;
        private DispatcherQueueTimer? _levelDragTimer;
        /// <summary>While a finger drags, the level goes out this often at most (each write asks the screen or Windows).</summary>
        private const int LevelSendMs = 80;

        /// <summary>One slider as drawn: its value over its track, its icon under it.</summary>
        private sealed class LevelView
        {
            public required LevelSlider Slider { get; init; }
            /// <summary>The whole column; its edge is the focus ring.</summary>
            public required Border El { get; init; }
            public required TextBlock Value { get; init; }
            public required Border Track { get; init; }
            public required Border Fill { get; init; }
            public required FontIcon Icon { get; init; }
            /// <summary>The number and the muted look it shows now (null: none yet), so a state that changed nothing of it sets nothing.</summary>
            public string? ShownText { get; set; }
            public bool? ShownMuted { get; set; }
            private double _level;

            /// <summary>The fill glides to this level (the first one it is given shows at once).</summary>
            public void Show(double level) => SliderMotion.To(this, level, Draw);

            /// <summary>The fill again at the level it shows, once the track has a size.</summary>
            public void Redraw() => Draw(_level);

            private void Draw(double level)
            {
                _level = level;
                Fill.Height = LevelSliders.FillHeight(level, Track.ActualHeight, Track.Width);
            }
        }

        /// <summary>A slider under a finger: what it was last dragged to and not sent yet.</summary>
        private sealed class LevelDrag
        {
            public required LevelView View { get; init; }
            public required uint Pointer { get; init; }
            public int? Unsent { get; set; }
        }

        // ── The column ──────────────────────────────────────────────────

        // The room at the column's sides, and between its two sliders.
        private const double LevelPad = 4, LevelGap = 10;

        /// <summary>How wide the column is now: the token's width, 0 while it is set aside.</summary>
        private double LevelsWidth => _levelsAside ? 0 : Metrics.GameMenu.LevelColumnWidth;

        /// <summary>
        /// The column's place, for the menu's frame to put at its left: as tall as the frame, a hairline between it and the
        /// page. <paramref name="top"/> and <paramref name="foot"/> are the frame's own margins there.
        /// </summary>
        private static Border NewLevelHost(double top, double foot, Microsoft.UI.Xaml.Media.Brush? background = null) => new()
        {
            Padding = new Thickness(LevelPad, top, LevelPad - 1, foot), Background = background,
            BorderBrush = Paint(Palette.LightAt(Theming.Opacity.Fill)), BorderThickness = new Thickness(0, 0, 1, 0),
        };

        /// <summary>
        /// Brightness in the column's upper half, the volume in its lower one. The volume alone keeps its half, so it is in
        /// the same place with and without the brightness.
        /// </summary>
        private void FillLevels()
        {
            if (_levelHost is not { } host) return;
            EndLevelDrag();
            _levelViews.Clear();
            var content = new Grid { RowSpacing = LevelGap };
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition());
            foreach (var slider in _levels.Shown)
            {
                var view = NewLevelView(slider);
                Grid.SetRow(view.El, slider == LevelSlider.Brightness ? 0 : 1);
                content.Children.Add(view.El);
                _levelViews.Add(view);
            }
            host.Child = content;
            host.Width = LevelsWidth;
            MarkLevels();
            if (_tourMenuShowing)
                foreach (var view in _levelViews) ShowLevel(view, view.Slider == LevelSlider.Brightness ? 60 : 50, muted: false); // the tour's sample
            else if (_menuState is { } st) UpdateLevelValues(st);
        }

        /// <summary>The column set aside, or back: the card and its window follow its width.</summary>
        private void FitLevels()
        {
            if (_levelHost is not { } host) return;
            host.Width = LevelsWidth;
            host.Visibility = _levelsAside ? Visibility.Collapsed : Visibility.Visible;
            if (_menuSidebar != null) _menuSidebar.Width = CardWidth;
            FitMenuList();
            FitQuickWindowToBoard();
        }

        /// <summary>
        /// While Command Center's board is edited the sliders stay where they are, unless the card, the edit panel beside
        /// it and the column don't fit the screen together (a large Interface size): then the column is away until it ends.
        /// </summary>
        private void MakeRoomForBoardPanel(bool editing)
        {
            _levels.Leave();
            double room = _menuRoom > 0 ? _menuRoom : InterfaceScale.DesignWidth;
            // The token's width, not LevelsWidth: that is 0 once the column is aside, and the answer would flip each rebuild.
            bool aside = editing && 2 * _menuSidebarWidth + 3 * QuickCardMargin + Metrics.GameMenu.LevelColumnWidth > room;
            if (aside == _levelsAside) return;
            _levelsAside = aside;
            FitLevels();
        }

        /// <summary>The menu lets go of the column (it closed, or is built again).</summary>
        private void ForgetLevels()
        {
            EndLevelDrag();
            _levels.Leave();
            ShowLevelHints(); // none: the card's line is taken off its frame, which is kept
            _menuHintsLevels = null;
            _levelHost = null;
            _levelsAside = false;
            _menuRowsComing = false;
            _levelViews.Clear();
        }

        private LevelView NewLevelView(LevelSlider slider)
        {
            double wide = Metrics.GameMenu.LevelTrackWidth;
            var value = new TextBlock { Text = "—", FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.Bold, HorizontalAlignment = HorizontalAlignment.Center };
            var fill = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = wide, CornerRadius = Shape.PillCorner(wide) };
            var track = new Border
            {
                Width = wide, HorizontalAlignment = HorizontalAlignment.Center, CornerRadius = Shape.PillCorner(wide),
                Background = Paint(Palette.LightAt(Theming.Opacity.Strong)), Child = fill,
            };
            // A finger may take hold anywhere across the column, not only on the track.
            var hold = new Border { Background = Paint(Palette.Clear), Child = track };
            var icon = new FontIcon { Glyph = LevelGlyph(slider, muted: false), FontSize = TypeRamp.Subtitle, HorizontalAlignment = HorizontalAlignment.Center };
            var iconHold = new Border { Background = Paint(Palette.Clear), Child = icon, Padding = new Thickness(0, 8, 0, 4) };

            var content = new Grid();
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowSpacing = 6;
            content.Children.Add(value);
            Grid.SetRow(hold, 1);
            content.Children.Add(hold);
            Grid.SetRow(iconHold, 2);
            content.Children.Add(iconHold);
            var el = new Border
            {
                Child = content, CornerRadius = Shape.CornerXL, Padding = new Thickness(0, 6, 0, 2), Background = Paint(Palette.Clear),
                BorderThickness = Shape.FocusRingThicknessLarge, BorderBrush = _menuNoEdge,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(el, L10n.Get(slider == LevelSlider.Brightness ? "Brightness" : "Volume"));
            var view = new LevelView { Slider = slider, El = el, Value = value, Track = track, Fill = fill, Icon = icon };
            track.SizeChanged += (_, _) => view.Redraw();
            if (_tourMenuShowing) return view;
            hold.PointerPressed += (_, e) => PressLevel(view, hold, e);
            hold.PointerMoved += (_, e) => { if (_levelDrag is { } drag && drag.View == view && drag.Pointer == e.Pointer.PointerId) DragLevel(view, e); };
            hold.PointerReleased += (_, e) => { if (_levelDrag is { } drag && drag.View == view && drag.Pointer == e.Pointer.PointerId) hold.ReleasePointerCapture(e.Pointer); };
            hold.PointerCaptureLost += (_, _) => { if (_levelDrag?.View == view) EndLevelDrag(); };
            if (slider == LevelSlider.Volume)
                iconHold.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    if (!LevelsTakeInput || _menuState == null || ThemePreview.Holds(PreviewGate.QuickAccessChange)) return;
                    MenuToggleMute();
                    UiSound.Play(ElementSoundKind.Invoke);
                };
            return view;
        }

        private static string LevelGlyph(LevelSlider slider, bool muted) => slider == LevelSlider.Brightness ? "\uE706" : muted ? "\uE74F" : "\uE767";

        /// <summary>
        /// The menu's focus ring round the slider the cursor is on, as round a tile: in the accent while it is held, and its
        /// bar in the accent too then, or while a finger drags it.
        /// </summary>
        private void MarkLevels()
        {
            foreach (var view in _levelViews)
            {
                bool on = view.Slider == _levels.At, held = on && _levels.Held, moving = held || _levelDrag?.View == view;
                var fill = moving ? Palette.AccentBrush : LevelBrush(ref _levelMutedBrush, Palette.TextSecondary);
                var text = on || moving ? LevelBrush(ref _levelLitBrush, Palette.Text) : LevelBrush(ref _levelMutedBrush, Palette.TextSecondary);
                var edge = held ? Palette.AccentBrush : on ? Palette.FocusRingBrush : _menuNoEdge;
                // Set only where it changes (the property gives back the brush that was set), as UpdateMenuFocus does: a
                // move anywhere else in the menu touches nothing here.
                if (!ReferenceEquals(view.Fill.Background, fill)) view.Fill.Background = fill;
                if (!ReferenceEquals(view.Value.Foreground, text)) view.Value.Foreground = text;
                if (!ReferenceEquals(view.Icon.Foreground, text)) view.Icon.Foreground = text;
                if (!ReferenceEquals(view.El.BorderBrush, edge)) view.El.BorderBrush = edge;
            }
        }

        // The sliders' muted and lit colours: one brush each for all of their parts, every opening, rather than new ones at
        // every mark. Two at most; each is made again once the palette's colour differs from its own (LevelBrush).
        private Microsoft.UI.Xaml.Media.SolidColorBrush? _levelMutedBrush, _levelLitBrush;

        /// <summary><paramref name="brush"/>, made again only when the palette's colour is no longer the one it has.</summary>
        private static Microsoft.UI.Xaml.Media.SolidColorBrush LevelBrush(ref Microsoft.UI.Xaml.Media.SolidColorBrush? brush, Windows.UI.Color color) =>
            brush is { } kept && kept.Color == color ? kept : brush = Paint(color);

        // ── Values ──────────────────────────────────────────────────────

        private static double? LevelOf(JsonObject st, LevelSlider slider) => slider == LevelSlider.Brightness ? MenuBrightness(st) : MenuVolume(st);

        /// <summary>The levels as the menu's state has them; Brightness comes or goes as the screen reports one.</summary>
        private void UpdateLevels(JsonObject st)
        {
            if (_levelHost == null || _tourMenuShowing) return;
            if (_levels.Show(LevelSliders.For(DeviceProfile.IsLivingRoom, MenuBrightness(st) != null)))
            {
                FillLevels();
                UpdateMenuFocus(); // a held slider that went is let go: the hints say so
            }
            else UpdateLevelValues(st);
        }

        private void UpdateLevelValues(JsonObject st)
        {
            foreach (var view in _levelViews)
                ShowLevel(view, LevelOf(st, view.Slider), view.Slider == LevelSlider.Volume && Bool(Obj(st, "sys"), "mute") == true);
        }

        private static void ShowLevel(LevelView view, double? level, bool muted)
        {
            // The state comes every second: only what it changed is set.
            string text = level is double l ? $"{l:0}" : "—";
            if (view.ShownText != text) view.Value.Text = view.ShownText = text;
            if (view.ShownMuted != muted)
            {
                view.ShownMuted = muted;
                view.Icon.Glyph = LevelGlyph(view.Slider, muted);
                view.Fill.Opacity = muted ? 0.4 : 1;
            }
            view.Show(level ?? 0);
        }

        /// <summary>
        /// The level 5 up or down (sent as the widget sends it), knocking against the end when it can't go further. As
        /// with a finger's drag, only the sliders follow at once: nothing else in the menu shows these levels.
        /// </summary>
        private void StepLevel(LevelSlider slider, int dir)
        {
            if (_menuState is not { } st || LevelOf(st, slider) is not double before) return;
            if (ThemePreview.Holds(PreviewGate.QuickAccessChange)) return;
            int level = ScarlettMenu.StepPercent((int)before, dir);
            _menuLocalAt = DateTime.UtcNow; // a state read before this doesn't put the old level back
            if (slider == LevelSlider.Brightness) Sub(st, "disp")["bright"] = level;
            else Sub(st, "sys")["vol"] = level;
            UpdateLevelValues(st);
            SendLevel(slider, level);
            if (level == before) { if (_levelViews.FirstOrDefault(v => v.Slider == slider) is { } view) SliderMotion.Bump(view.Track, dir, upright: true); }
            else UiSound.Play(ElementSoundKind.Focus);
        }

        // Off the UI thread, the last one set always the last one out.
        private readonly LevelSends _levelSends = new((slider, level) => CommandCenterBridge.SetLevel(slider == LevelSlider.Brightness, level));
        /// <summary>How long Scarlett's closing waits for a level still on its way.</summary>
        private const int LevelsFinishMs = 250;

        /// <summary>A slider's level out to the screen or Windows (<see cref="LevelSends"/>).</summary>
        private void SendLevel(LevelSlider slider, int level) => _levelSends.Set(slider, level);

        /// <summary>
        /// A state read while a level set here was still on its way has the one from before it: the menu's own stays in
        /// <paramref name="st"/> until the next read. <paramref name="mark"/>: LevelSends.Mark as the read began.
        /// </summary>
        private void KeepLevelsOnTheirWay(JsonObject st, (int Brightness, int Volume) mark)
        {
            if (_menuState is not { } shown) return;
            if (_levelSends.Changed(LevelSlider.Volume, mark) && MenuVolume(shown) is double volume) Sub(st, "sys")["vol"] = volume;
            if (_levelSends.Changed(LevelSlider.Brightness, mark) && MenuBrightness(shown) is double brightness) Sub(st, "disp")["bright"] = brightness;
        }

        /// <summary>The sound off, or on again (a tap on the volume slider's icon, the System tab's row).</summary>
        private void MenuToggleMute()
        {
            bool on = !(Bool(Obj(_menuState, "sys"), "mute") ?? false);
            Local(st => Sub(st, "sys")["mute"] = on);
            CommandCenterBridge.Run(new JsonObject { ["t"] = "mute", ["on"] = on });
        }

        // ── The controller ──────────────────────────────────────────────

        /// <summary>The sliders are there to be used: the menu is open with nothing over it.</summary>
        private bool LevelsTakeInput =>
            _menuOpen && !_menuResuming && !_tourMenuShowing && _picker == null && _menuAsk == null && _menuClose == ""
            && !(_homeMenuClosing != null && _homeMenuClosing == _menuVisuals)
            && _levelHost != null && !_levelsAside;

        /// <summary>Outward from the menu's outer column: the cursor goes onto the slider level with it.</summary>
        private void EnterLevels()
        {
            if (!LevelsTakeInput || _levelViews.Count == 0) return;
            double Middle(FrameworkElement el)
            {
                try { return el.TransformToVisual(GameMenuOverlay).TransformPoint(new Windows.Foundation.Point(0, el.ActualHeight / 2)).Y; }
                catch { return 0; }
            }
            double from = _model.Cursor >= 0 && _model.Cursor < _menuItems.Count ? Middle(_menuItems[_model.Cursor].El) : 0;
            _levels.Enter(_levelViews.MinBy(v => Math.Abs(Middle(v.El) - from))!.Slider);
            UpdateMenuFocus();
            UiSound.Play(ElementSoundKind.Focus);
        }

        /// <summary>
        /// A press while the cursor is on a slider: up and down go between the two, right back to where the cursor was in
        /// the menu, and A holds the slider (<see cref="HeldLevelInput"/>).
        /// </summary>
        private void LevelInput(PadButton b)
        {
            switch (b)
            {
                case PadButton.Up or PadButton.Down:
                    if (!_levels.Move(b == PadButton.Down ? 1 : -1)) return;
                    break;
                case PadButton.Right when TowardLevels < 0:
                case PadButton.Left when TowardLevels > 0:
                    _levels.Leave();
                    break;
                case PadButton.A when _levels.At is { } at && _menuState is { } st && LevelOf(st, at) != null:
                    _levels.Hold();
                    UpdateMenuFocus();
                    UiSound.Play(ElementSoundKind.Invoke);
                    return;
                default:
                    return;
            }
            UpdateMenuFocus();
            UiSound.Play(ElementSoundKind.Focus);
        }

        /// <summary>
        /// A press while a slider is held, as with a held tile: up and down change its level, A or B lets go (B doesn't
        /// close the menu then). LT / RT are left to the menu, everything else does nothing. True when it was taken.
        /// </summary>
        private bool HeldLevelInput(PadButton b)
        {
            if (!_levels.Held || _levels.At is not { } at) return false;
            switch (b)
            {
                case PadButton.LT or PadButton.RT:
                    return false;
                case PadButton.Up or PadButton.Down:
                    StepLevel(at, b == PadButton.Up ? 1 : -1);
                    break;
                case PadButton.A or PadButton.B:
                    _levels.LetGo();
                    UpdateMenuFocus();
                    UiSound.Play(b == PadButton.A ? ElementSoundKind.Invoke : ElementSoundKind.GoBack);
                    break;
            }
            return true;
        }

        // The hints while a slider is held: on the card a line of their own for as long as it is (not kept with the card's
        // frame), in the in-game menu's footer one beside the others.
        private FrameworkElement? _cardHintsLevels, _menuHintsLevels;
        // The foot the card's line is in: asked for its Parent once the card is out of its window, the line may have none.
        private Panel? _cardHintsLevelsHost;

        /// <summary>The hints that say how to adjust a held slider and let go, in the usual ones' place. True while they show.</summary>
        private bool ShowLevelHints()
        {
            bool held = _levels.Held;
            if (_menuHintsLevels != null) _menuHintsLevels.Visibility = held ? Visibility.Visible : Visibility.Collapsed;
            if (held && _cardHintsLevels == null && _cardHintsHost != null)
            {
                _cardHintsLevels = CardHintsLine(new[] { ("↑↓", MenuText("Adjust")), ("A/B", MenuText("Done")) });
                _cardHintsLevelsHost = _cardHintsHost;
                _cardHintsLevelsHost.Children.Add(_cardHintsLevels);
            }
            else if (!held && _cardHintsLevels != null)
            {
                _cardHintsLevelsHost?.Children.Remove(_cardHintsLevels);
                _cardHintsLevels = null;
                _cardHintsLevelsHost = null;
            }
            return held;
        }

        // ── A finger, or the mouse ──────────────────────────────────────

        private void PressLevel(LevelView view, UIElement hold, PointerRoutedEventArgs e)
        {
            e.Handled = true;
            if (_levelDrag != null || !LevelsTakeInput || _menuState is not { } st || LevelOf(st, view.Slider) == null) return;
            if (ThemePreview.Holds(PreviewGate.QuickAccessChange) || !hold.CapturePointer(e.Pointer)) return;
            _levelDrag = new LevelDrag { View = view, Pointer = e.Pointer.PointerId };
            _levels.LetGo(); // the finger has them now; the cursor stays where it is
            UpdateMenuFocus();
            if (_levelDragTimer == null)
            {
                var timer = _levelDragTimer = DispatcherQueue.CreateTimer();
                _host.Lifetime.Defer(timer.Stop, "the sliders' drag timer");
                timer.Interval = TimeSpan.FromMilliseconds(LevelSendMs);
                timer.IsRepeating = true;
                timer.Tick += (_, _) => SendDraggedLevel();
            }
            DragLevel(view, e);
            SendDraggedLevel();
            _levelDragTimer.Start();
        }

        private void DragLevel(LevelView view, PointerRoutedEventArgs e)
        {
            e.Handled = true;
            if (_levelDrag is not { } drag || _menuState is not { } st) return;
            int level = LevelSliders.LevelAt(e.GetCurrentPoint(view.Track).Position.Y, view.Track.ActualHeight, view.Track.Width);
            if (LevelOf(st, view.Slider) == level) return;
            // The sliders alone follow the finger: the rest of the menu doesn't show these levels.
            _menuLocalAt = DateTime.UtcNow;
            if (view.Slider == LevelSlider.Brightness) Sub(st, "disp")["bright"] = level;
            else Sub(st, "sys")["vol"] = level;
            drag.Unsent = level;
            UpdateLevelValues(st);
        }

        /// <summary>The level the finger is at now, if it hasn't gone out yet.</summary>
        private void SendDraggedLevel()
        {
            if (_levelDrag is not { Unsent: { } level } drag) return;
            drag.Unsent = null;
            _menuLocalAt = DateTime.UtcNow;
            SendLevel(drag.View.Slider, level);
        }

        private void EndLevelDrag()
        {
            if (_levelDrag == null) return;
            SendDraggedLevel();
            _levelDrag = null;
            _levelDragTimer?.Stop();
            MarkLevels();
        }
    }
}
