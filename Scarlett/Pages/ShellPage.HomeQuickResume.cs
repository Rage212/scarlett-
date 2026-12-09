using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    /// <summary>
    /// Home's Quick Resume strip (design B): small cards above "Jump back in" for the game running in the
    /// background and the suspended ones. Also the game-state-aware main button: Return to game (running),
    /// Resume (suspended) or Play (closed).
    /// </summary>
    public sealed partial class ShellPage
    {
        private enum GameRunState { Closed, Running, Suspended }

        private readonly List<(Game Game, Border Card)> _qrCards = new();
        // Gameplay clips on Home's cards: the thumbnail shows the clip's first frame, and plays it when highlighted.
        private readonly Dictionary<Border, (Border Thumb, ImageBrush Brush, ClipSheet Sheet)> _qrClips = new();
        private SheetPlayer? _qrClipPlayer;
        private readonly List<GameRunState> _qrStates = new();

        /// <summary>Unselected cards: the game still running gets a green edge, the rest none.</summary>
        private static Brush RestBorder(GameRunState state) =>
            state == GameRunState.Running ? new SolidColorBrush(Palette.Alpha(Palette.Accent, 0x99)) : NoRing;
        private string? _qrMembers;
        private int _qrIndex;
        /// <summary>Game that Scarlett paused with Esc before going Home (Return to game presses Esc again).</summary>
        private string? _pausedKey;

        private static GameRunState RunState(Game g) =>
            QuickResume.IsSuspended(g.Key) ? GameRunState.Suspended
            : PowerService.ForegroundGame?.Key == g.Key ? GameRunState.Running
            : GameRunState.Closed;

        /// <summary>Running game first, then suspended ones (most recent first).</summary>
        private List<Game> QuickResumeGames()
        {
            var list = new List<Game>();
            if (PowerService.ForegroundGame is Game running && !running.IsApp) list.Add(running);
            foreach (var s in QuickResume.Games.OrderByDescending(x => x.At))
                if (LibraryService.Games.FirstOrDefault(x => x.Key == s.Key) is Game g && list.All(x => x.Key != g.Key)) list.Add(g);
            return list;
        }

        private bool StripVisible => _qrCards.Count > 0;

        // ── Layout "row": Quick Resume games first in the row ──
        private static string StudioResumePlacement => Appearance.Studio?.ResumePlacement ?? SettingsStore.Data.HomeQuickResume;
        private bool RowLayout => StudioResumePlacement == "row";
        private bool DockLayout => StudioResumePlacement == "dock";
        private static double GroupGap => Metrics.HomeRow.GroupGap;
        private int _qrInRow;
        private StackPanel? _qrLabel;
        private TextBlock? _jumpLabel;

        private static SolidColorBrush Green => Palette.AccentBrush;

        /// <summary>State badge on individual Quick Resume covers.</summary>
        private static Border RunBadge(Game g)
        {
            bool running = RunState(g) == GameRunState.Running;
            return new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8),
                CornerRadius = Shape.CornerLarge, Padding = new Thickness(8, 2, 8, 3),
                Background = new SolidColorBrush(Palette.Alpha(Palette.SurfaceSunken, 0xDF)),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 5,
                    Children =
                    {
                        new FontIcon
                        {
                            Glyph = running ? "\uE768" : "\uE769", FontSize = TypeRamp.Caption,
                            Foreground = running ? Green : new SolidColorBrush(Palette.Text),
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new TextBlock
                        {
                            Text = running ? L10n.Get("Running") : L10n.Get("Suspended"), FontSize = TypeRamp.Caption, FontWeight = TypeRamp.SemiBold,
                            Foreground = new SolidColorBrush(Palette.Text),
                        },
                    },
                },
            };
        }

        /// <summary>Standalone heading; the grouped row draws its own labels when Quick Resume shares it.</summary>
        private void UpdateJumpLabel() =>
            JumpLabel.Visibility = SettingsStore.Data.MinimalHomeUi || _qrInRow > 0 || (!DockLayout && !RowLayout && _qrCards.Count > 0)
                ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>Show the two section headings above the covers in Row layout.</summary>
        private void UpdateGroupDecor()
        {
            bool on = _qrInRow > 0;
            if (_qrLabel == null)
            {
                var heading = new SolidColorBrush(Palette.TextSecondary);
                _qrLabel = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    IsHitTestVisible = false,
                    Children =
                    {
                        new Border
                        {
                            Width = 6, Height = 6, CornerRadius = Shape.PillCorner(6), Background = Green,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new TextBlock { Text = L10n.Get("QuickResume"), FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, Foreground = heading },
                    },
                };
                _jumpLabel = new TextBlock { Text = L10n.Get("JumpBackIn"), FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, Foreground = heading, IsHitTestVisible = false };
                RowLabels.Children.Add(_qrLabel);
                _qrLabel.SizeChanged += (_, _) => LayoutHomeRow();
                RowLabels.Children.Add(_jumpLabel);
            }
            var vis = on ? Visibility.Visible : Visibility.Collapsed;
            _qrLabel.Visibility = _jumpLabel!.Visibility = vis;
            UpdateJumpLabel();
            RowHost.Height = on ? 258 : 232;
        }

        /// <summary>The hero shows the strip card you came from, otherwise the focused "Jump back in" tile.</summary>
        private bool _heroFromStrip;

        private Game? HeroGame =>
            _heroFromStrip && _qrIndex < _qrCards.Count ? _qrCards[_qrIndex].Game
            : _homeIndex < _recent.Count ? _recent[_homeIndex] : null;

        /// <summary>Rebuild the strip and the hero button (game started/closed, suspended/resumed).</summary>
        private void RefreshQuickResumeUi()
        {
            if (!_homePresenting) return;
            var games = QuickResumeGames();
            var keys = string.Join("|", games.Select(g => g.Key + ":" + RunState(g)));
            if (RowLayout)
            {
                if (_qrCards.Count > 0 || QrStrip.Visibility == Visibility.Visible) BuildStrip(new List<Game>());
                if (keys != (string?)QrStrip.Tag) { QrStrip.Tag = keys; _qrMembers = null; Rebuild(); } // badges follow the state
                UpdatePlayButton();
                UpdateHeroMeta();
                return;
            }
            if (keys != (string?)QrStrip.Tag)
            {
                bool membersChanged = string.Join("|", games.Select(g => g.Key)) != _qrMembers;
                QrStrip.Tag = keys;
                _qrMembers = string.Join("|", games.Select(g => g.Key));
                BuildStrip(games);
                if (membersChanged) Rebuild(); // games in Quick Resume leave "Jump back in" (and come back)
            }
            UpdatePlayButton();
            UpdateHeroMeta();
        }

        private void BuildStrip(List<Game> games)
        {
            QrStrip.Children.Clear();
            QrDockList.Children.Clear();
            _qrCards.Clear();
            _qrClipPlayer?.Stop();
            _qrClips.Clear();
            _qrStates.Clear();
            bool dock = DockLayout;
            if (games.Count == 0)
            {
                QrStrip.Visibility = Visibility.Collapsed;
                QrStripRow.Visibility = Visibility.Collapsed;
                QrDock.Visibility = Visibility.Collapsed;
                DockScrim.Opacity = 0;
                UpdateJumpLabel();
                CompactHero(false);
                _heroFromStrip = false;
                if (_zone == Zone.Strip) SetZone(Zone.Content);
                return;
            }
            QrStrip.Visibility = dock ? Visibility.Collapsed : Visibility.Visible;
            QrStripRow.Visibility = QrStrip.Visibility;
            QrDock.Visibility = dock ? Visibility.Visible : Visibility.Collapsed;
            DockScrim.Opacity = dock ? 1 : 0;
            if (dock) FitDock();
            CompactHero(!dock); // the panel sits beside the hero, so it doesn't need the room
            UpdateJumpLabel();
            var host = dock ? QrDockList : QrStrip;
            if (dock)
            {
                long held = QuickResume.Games.Sum(x => x.CommitBytes);
                QrDockInfo.Text = L10n.Format(games.Count == 1 ? "OneGame" : "GameCount", games.Count) + (held > 0 ? L10n.Format("0GB", (held / 1073741824.0).ToString("0.0")) : "");
            }
            foreach (var g in games)
            {
                var state = RunState(g);
                var entry = QuickResume.Games.FirstOrDefault(x => x.Key == g.Key);
                var thumb = new Border { Width = dock ? 88 : 72, Height = dock ? 50 : 40, CornerRadius = Shape.CornerSmall, Background = new SolidColorBrush(Palette.ArtPlaceholder) };
                // The clip (first frame, plays when highlighted); without one, the game's art.
                var sheet = SettingsStore.Data.ClipsOnHome ? ClipSheet.Ready(entry?.Clip) : null;
                ImageBrush? sheetBrush = null;
                if (sheet != null) thumb.Background = sheetBrush = sheet.CreateBrush();
                else if (SettingsStore.Data.ClipsOnHome && entry?.Clip != null)
                {
                    _ = ClipSheet.LoadAsync(entry.Clip).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (t.Result != null) { QrStrip.Tag = null; RefreshQuickResumeUi(); } // rebuild with the clip
                    }), TaskScheduler.Default);
                }
                if (sheet == null)
                {
                    thumb.Height = thumb.Width / ArtworkService.LandscapeAspect;
                    _ = LoadArtAsync(g, ArtKind.Landscape, 240, source =>
                        thumb.Background = new ImageBrush { ImageSource = source, Stretch = Stretch.UniformToFill });
                }
                string sub = state == GameRunState.Running ? "● Running" : "Suspended " + AgoShort(entry?.At ?? DateTime.Now);
                var card = new Border
                {
                    // Panel cards use the row's look: rounded like its tiles, the same white ring when selected.
                    CornerRadius = Shape.CornerXL, Padding = dock ? new Thickness(4) : new Thickness(4, 4, 14, 4), BorderThickness = Shape.FocusRingThicknessLarge, BorderBrush = RestBorder(state),
                    Background = new SolidColorBrush(Palette.LightAt(dock ? Theming.Opacity.Subtle : Theming.Opacity.Fill)),
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10,
                        Children =
                        {
                            thumb,
                            new StackPanel
                            {
                                VerticalAlignment = VerticalAlignment.Center, Spacing = 1,
                                Children =
                                {
                                    new TextBlock { Text = g.Name, FontSize = dock ? TypeRamp.Body : TypeRamp.BodySmall, FontWeight = TypeRamp.Bold, MaxWidth = dock ? 170 : 180, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = dock ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap, MaxLines = dock ? 2 : 1 },
                                    new TextBlock { Text = sub, FontSize = TypeRamp.Label, Foreground = state == GameRunState.Running ? Palette.AccentBrush : new SolidColorBrush(Palette.TextSecondary) },
                                },
                            },
                        },
                    },
                };
                int index = _qrCards.Count;
                card.Tapped += (_, _) => { if (_zone == Zone.Strip && _qrIndex == index) StripActivate(); else { _qrIndex = index; SetZone(Zone.Strip, index); } };
                _qrCards.Add((g, card));
                if (sheet != null && sheetBrush != null) _qrClips[card] = (thumb, sheetBrush, sheet);
                _qrStates.Add(state);
                host.Children.Add(card);
            }
            _qrIndex = Math.Clamp(_qrIndex, 0, _qrCards.Count - 1);
            RefreshStripRing();
        }

        private bool _heroCompact;

        /// <summary>Make room for the strip: the hero moves up and its logo area gets a little smaller.</summary>
        private void CompactHero(bool compact)
        {
            _heroCompact = compact;
            FitHero();
        }

        /// <summary>
        /// Size Home's artwork and the hero text above the game row for the screen. Home is designed for a screen 720
        /// high. A shorter one (an ultrawide scaled up, a larger Interface size) would push the text into the row, so
        /// it gives up what it is short by: first the space above the text, then logo height, then line spacing.
        /// </summary>
        private void FitHero()
        {
            double width = Root.ActualWidth, height = Root.ActualHeight;
            if (width <= 0 || height <= 0) return;
            // The artwork follows the width, but on a very wide screen that is taller than the screen itself: keep
            // its faded lower edge behind the row instead of below the screen.
            HeroHost.Height = Math.Round(Math.Min(width * 0.36, height * 0.86));

            double top = _heroCompact ? 84 : 124, spacing = _heroCompact ? 8 : 12, logo = _heroCompact ? 92 : 120;
            double fontSize = _heroCompact ? TypeRamp.Spotlight : TypeRamp.Hero, lineHeight = _heroCompact ? 44 : 52;
            double shortBy = Math.Max(0, InterfaceScale.DesignHeight - height);
            double fromTop = Math.Min(shortBy, top - 72);
            shortBy -= fromTop;
            double fromLogo = Math.Min(shortBy, logo - 56);
            shortBy -= fromLogo;
            double fromSpacing = Math.Min(shortBy / 4, spacing - 4); // four gaps between the hero's lines
            logo -= fromLogo;

            HeroPanel.Margin = new Thickness(64, top - fromTop, 0, 0);
            HeroPanel.Spacing = spacing - fromSpacing;
            HeroLogoBox.Height = logo;
            HeroLogo.MaxHeight = logo;
            HeroTitle.FontSize = fontSize;
            HeroTitle.LineHeight = lineHeight;
            HeroTitle.MaxLines = logo >= lineHeight * 2 ? 2 : 1;
        }

        /// <summary>
        /// Coming back to Home with games in Quick Resume: the hero shows the last one (the game still running,
        /// otherwise the most recently suspended) with Resume / Return to game selected, so A puts you back in.
        /// </summary>
        private void FocusLastQuickResume()
        {
            if (_tab != Tab.Home || _pageOpen || _menuOpen) return;
            // Focus starts on the game's card (not the button), so Left / Right browse games right away;
            // the hero above shows it with Resume, and A resumes.
            _heroKey = null;
            if (RowLayout)
            {
                if (_qrInRow == 0) return;
                _homeIndex = 0;
                SetZone(Zone.Content);
            }
            else
            {
                if (_qrCards.Count == 0) return;
                _qrIndex = 0;
                SetZone(Zone.Strip, 0);
            }
        }

        private static string AgoShort(DateTime at)
        {
            var t = DateTime.Now - at;
            return t.TotalMinutes < 1 ? "just now" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} ago" : $"{(int)t.TotalMinutes} min ago";
        }

        /// <summary>A new accent or highlight: the running game's card edge is a see-through copy of the accent, so it's
        /// painted again (everything else here uses the shared brushes, which follow by themselves).</summary>
        private void OnColorsChanged()
        {
            for (int i = 0; i < _qrCards.Count && i < _qrStates.Count; i++)
                if (!(_zone == Zone.Strip && i == _qrIndex)) _qrCards[i].Card.BorderBrush = RestBorder(_qrStates[i]);
        }

        private void RefreshStripRing()
        {
            for (int i = 0; i < _qrCards.Count; i++)
            {
                bool on = _zone == Zone.Strip && i == _qrIndex;
                _qrCards[i].Card.BorderBrush = on ? RingBrush : RestBorder(_qrStates[i]);
                if (on) _qrCards[i].Card.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.5, HorizontalAlignmentRatio = 0.5 });
            }
            // The highlighted card plays its clip; the others show their first frame.
            var focused = _homePresenting && _zone == Zone.Strip && _qrIndex < _qrCards.Count ? _qrCards[_qrIndex].Card : null;
            if (focused != null && _qrClips.TryGetValue(focused, out var c))
                (_qrClipPlayer ??= new SheetPlayer(DispatcherQueue)).Play(c.Thumb, c.Brush, c.Sheet, loop: false);
            else _qrClipPlayer?.Stop();
        }

        /// <summary>
        /// The panel must end above the row's big focused tile (it grows up out of the row), so its list gets
        /// the height that's left and scrolls if there are more games than that.
        /// </summary>
        private int _fitTries;
        private bool _fadeHooked;

        /// <summary>Fade the bottom while more games are below.</summary>
        private void UpdateDockFade() =>
            QrDockFade.Visibility = QrDockScroll.ScrollableHeight > 1 && QrDockScroll.VerticalOffset < QrDockScroll.ScrollableHeight - 1 ? Visibility.Visible : Visibility.Collapsed;

        private void FitDock()
        {
            try
            {
                var rowTop = RowHost.TransformToVisual(HomeView).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                double bigTileTop = rowTop + RowHost.Height - RingPad - FocusH - RingPad; // where the ring of a focused tile starts
                var listTop = QrDockScroll.TransformToVisual(HomeView).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                if (rowTop <= 0 || listTop <= 0)
                {
                    if (++_fitTries < 20) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitDock); // not laid out yet
                    return;
                }
                _fitTries = 0;
                QrDockScroll.MaxHeight = Math.Max(80, bigTileTop - 14 - listTop);
                if (!_fadeHooked)
                {
                    _fadeHooked = true;
                    QrDockScroll.ViewChanged += (_, _) => UpdateDockFade();
                    QrDockScroll.SizeChanged += (_, _) => UpdateDockFade();
                    QrDockList.SizeChanged += (_, _) => UpdateDockFade();
                }
                UpdateDockFade();
            }
            catch { }
        }

        private bool StripInput(PadButton b)
        {
            if (DockLayout)
            {
                switch (b)
                {
                    case PadButton.Up when _qrIndex > 0: _qrIndex--; SetZone(Zone.Strip, _qrIndex); break;
                    case PadButton.Up: SetZone(Zone.Header, HeaderItems().Count - 1); break;
                    case PadButton.Down when _qrIndex < _qrCards.Count - 1: _qrIndex++; SetZone(Zone.Strip, _qrIndex); break;
                    case PadButton.Down: SetZone(Zone.Content); break;
                    case PadButton.Left: SetZone(Zone.Hero, OptionsButton.Visibility == Visibility.Visible ? 1 : 0); break;
                    case PadButton.B: SetZone(Zone.Content); break;
                    case PadButton.A: StripActivate(); break;
                    case PadButton.Y: StripClose(); break;
                    case PadButton.X: StripForceClose(); break;
                }
                return true;
            }
            switch (b)
            {
                case PadButton.Left when _qrIndex > 0: _qrIndex--; SetZone(Zone.Strip, _qrIndex); break;
                case PadButton.Right when _qrIndex < _qrCards.Count - 1: _qrIndex++; SetZone(Zone.Strip, _qrIndex); break;
                case PadButton.Up: SetZone(_homeIndex < _recent.Count ? Zone.Hero : Zone.Header, _homeIndex < _recent.Count ? 0 : HeaderItems().Count - 1); break;
                case PadButton.Down or PadButton.B: SetZone(Zone.Content); break;
                case PadButton.A: StripActivate(); break;
                case PadButton.Y: StripClose(); break;
                case PadButton.X: StripForceClose(); break;
            }
            return true;
        }

        private void StripActivate()
        {
            if (_qrIndex >= _qrCards.Count) return;
            _ = PlayByStateAsync(_qrCards[_qrIndex].Game);
        }

        private void StripForceClose() => StripClose();

        /// <summary>Y: close the game right away (running or suspended), after a warning about unsaved progress.</summary>
        private void StripClose()
        {
            if (_qrIndex >= _qrCards.Count) return;
            CloseGameWithWarning(_qrCards[_qrIndex].Game);
        }

        /// <summary>Close a running or suspended game right away, after a warning about unsaved progress.</summary>
        private void CloseGameWithWarning(Game g)
        {
            if (RunState(g) == GameRunState.Closed) return;
            Confirm(PanelSide.Full, L10n.Format("Close0ClosesRightAwayAnything", g.Name), L10n.Get("CloseGame"), async () =>
            {
                if (QuickResume.Games.FirstOrDefault(x => x.Key == g.Key) is { } entry)
                {
                    if (!await QuickResume.ForceCloseSuspendedAsync(entry)) { ShowToast(L10n.Format("WindowsDidntLetScarlettClose0", g.Name), ms: 4500); return; }
                }
                else GameSession.ForceClose(g);
                ShowToast(L10n.Format("0Closed", g.Name));
                _ = Task.Delay(800).ContinueWith(_ => DispatcherQueue.TryEnqueue(RefreshQuickResumeUi));
            });
        }

        /// <summary>The main action for a game, by its state: return to it, resume it, or start it.</summary>
        private async Task PlayByStateAsync(Game g)
        {
            switch (RunState(g))
            {
                case GameRunState.Running:
                    ReturnToRunning(g);
                    break;
                case GameRunState.Suspended:
                    SuspendRunningOtherThan(g);
                    await ResumeSuspendedAsync(g);
                    break;
                default:
                    OpenLaunch(g);
                    break;
            }
        }

        private void ReturnToRunning(Game g)
        {
            var hwnd = GameSession.MainWindow(g);
            if (hwnd == IntPtr.Zero) { ShowToast(L10n.Format("CouldnTFind0SWindow", g.Name)); return; }
            bool unpause = _pausedKey == g.Key;
            _pausedKey = null;
            LaunchMonitor.BringToFront(hwnd);
            if (unpause)
                _ = Task.Delay(250).ContinueWith(_ => { if (GameSession.IsForeground(hwnd)) GameSession.TapKey(GameSession.VkEscape); });
        }

        /// <summary>Starting or resuming another game: suspend the one running in the background first.</summary>
        private void SuspendRunningOtherThan(Game g)
        {
            if (!SettingsStore.Data.AutoSuspendOnSwitch) return;
            if (PowerService.ForegroundGame is not Game running || running.Key == g.Key || running.IsApp) return;
            var error = QuickResume.Suspend(running, paused: _pausedKey == running.Key);
            if (error != null) DebugLogger.Log($"[QuickResume] couldn't suspend {running.Name} before switching: {error}");
            else if (_pausedKey == running.Key) _pausedKey = null;
        }

        /// <summary>The hero's main button follows the focused game's state.</summary>
        private void UpdatePlayButton()
        {
            if (HeroGame is not Game g) return;
            var state = RunState(g);
            PlayLabel.Text = state switch { GameRunState.Running => L10n.Get("ReturnToGame"), GameRunState.Suspended => L10n.Get("Resume"), _ => L10n.Get("Play") };
            bool green = state == GameRunState.Running;
            PlayButton.Background = green ? Palette.AccentBrush : new SolidColorBrush(Palette.ButtonPrimary);
        }
    }
}
