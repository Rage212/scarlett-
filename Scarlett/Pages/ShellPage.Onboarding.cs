using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation;

namespace Scarlett.Pages
{
    /// <summary>
    /// The first-run tour: a guided walk through the real launcher. Each stop highlights one part of the screen and asks
    /// for the button that uses it (move along Home, open options, close them, switch tabs, ...); the press goes through
    /// to the launcher, so the user learns by doing. Buttons that would leave the tour (playing a game, closing one) are
    /// held back until it's over. Holding B for a second skips the tour; Settings → Updates and about can start it again.
    /// </summary>
    public sealed partial class ShellPage
    {
        private enum TourStop { Welcome, Browse, Options, CloseOptions, System, CloseSystem, Library, BackHome, QuickResume, GameMenu, GameMenuPreview, Done }

        private static readonly TimeSpan TourSkipHold = TimeSpan.FromSeconds(1.1);
        private static bool CanShowTourMenu => SettingsStore.Data.InGameMenu
            && (DeviceProfile.IsLivingRoom || (PowerService.Supported && PowerService.ScarlettControl && CommandCenterOpensMenu));

        /// <summary>
        /// The Command Center press still opens the menu. On an Ally it can be set to something else (Settings → In game →
        /// Button shortcuts), and then the tour's in-game menu stop would ask for a press that does something else.
        /// </summary>
        private static bool CommandCenterOpensMenu => AllyModel.Current == null
            || PressShortcuts.ActionFor(HoldShortcuts.CommandCenterSlot, SettingsStore.Data.PressShortcuts) == PressShortcuts.Default;

        private List<TourStop> _tourStops = new();
        private int _tourIndex;
        private int _tourMoves;
        private bool _tourMenuShowing;
        private DispatcherTimer? _tourTimer;
        private DateTime? _tourSkipSince;
        private int _tourNudge;

        private bool TourActive => WelcomeTour.Visibility == Visibility.Visible;
        private TourStop CurrentTourStop => _tourStops[_tourIndex];

        /// <summary>Start the tour the first time the launcher shows Home after setup; keep it on screen while it runs.</summary>
        private void ShowWelcomeTourIfNeeded()
        {
            var settings = SettingsStore.Data;
            if (Visibility != Visibility.Visible || !settings.OnboardingCompleted || settings.WelcomeTourCompleted)
            {
                if (TourActive) HideWelcomeTour();
                return;
            }
            if (TourActive)
            {
                CheckTourProgress();
                return;
            }
            if (_tab != Tab.Home || _menuOpen || _pageOpen) return;

            CloseAllPanels();
            _tourStops = new List<TourStop> { TourStop.Welcome, TourStop.Browse, TourStop.Options, TourStop.CloseOptions,
                TourStop.System, TourStop.CloseSystem, TourStop.Library, TourStop.BackHome, TourStop.QuickResume };
            if (CanShowTourMenu) _tourStops.AddRange(new[] { TourStop.GameMenu, TourStop.GameMenuPreview });
            _tourStops.Add(TourStop.Done);
            _tourIndex = 0;
            _tourSkipSince = null;
            if (_zone != Zone.Content) SetZone(Zone.Content, 0); // the tour starts on the game row
            WelcomeTour.Visibility = Visibility.Visible;
            if (_tourTimer == null)
            {
                _tourTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
                _tourTimer.Tick += (_, _) => TourTick();
            }
            if (LauncherIsActive) _tourTimer.Start();
            EnterTourStop();
            DebugLogger.Log("[Onboarding] tour started");
        }

        /// <summary>Settings → Updates and about → Take the tour.</summary>
        private void RestartWelcomeTour()
        {
            SettingsStore.Data.WelcomeTourCompleted = false;
            SettingsStore.Save();
            CloseAllPanels();
            if (_tab != Tab.Home) ShowTab(Tab.Home); // starts the tour
            else ShowWelcomeTourIfNeeded();
        }

        // ── Stops ───────────────────────────────────────────────────────

        /// <summary>Stops that don't fit the current state (no game to show options for) are passed over.</summary>
        private bool TourStopApplies(TourStop stop) => stop switch
        {
            TourStop.Options or TourStop.CloseOptions => HeroGame != null,
            _ => true,
        };

        private void EnterTourStop()
        {
            while (_tourIndex < _tourStops.Count - 1 && !TourStopApplies(CurrentTourStop)) _tourIndex++;
            _tourMoves = 0;
            var stop = CurrentTourStop;
            bool hasGame = HeroGame != null;
            bool moreTabs = IsTabVisible(Tab.GamePass) || IsTabVisible(Tab.Store) || IsTabVisible(Tab.Friends);

            (string title, string body, (string Glyph, string Text)[] prompt) = stop switch
            {
                TourStop.Welcome => (L10n.Get("TourWelcomeTitle"), L10n.Get("TourWelcomeBody"),
                    new[] { ("A", L10n.Get("StartTheTour")) }),
                TourStop.Browse => (L10n.Get("TourBrowseTitle"),
                    hasGame ? L10n.Get("TourBrowseBodyWithGame") : L10n.Get("TourBrowseBodyNoGame"),
                    new[] { ("◂ ▸", L10n.Get("MoveAlongTheRow")) }),
                TourStop.Options => (L10n.Get("TourOptionsTitle"),
                    PowerService.Supported ? L10n.Get("TourOptionsBodyPower") : L10n.Get("TourOptionsBodyPlain"),
                    new[] { ("≡", L10n.Get("OpenOptionsForThisGame")) }),
                TourStop.CloseOptions => (L10n.Get("TourCloseOptionsTitle"), L10n.Get("TourCloseOptionsBody"),
                    new[] { ("B", L10n.Get("CloseThePanel")) }),
                // The System panel's Performance rows are only there where Scarlett can set power (OpenSystem).
                TourStop.System => (L10n.Get("TourSystemTitle"),
                    PowerService.Supported ? L10n.Get("TourSystemBody") : L10n.Get("TourSystemBodyPlain"),
                    new[] { ("⧉", L10n.Get("OpenSystem")) }),
                TourStop.CloseSystem => (L10n.Get("TourCloseSystemTitle"), L10n.Get("TourCloseSystemBody"),
                    new[] { ("B", L10n.Get("CloseSystem")) }),
                TourStop.Library => (L10n.Get("TourLibraryTitle"),
                    moreTabs ? L10n.Get("TourLibraryBodyAllPages") : L10n.Get("TourLibraryBodyHomeAndLibrary"),
                    new[] { ("RB", L10n.Get("GoToLibrary")) }),
                TourStop.BackHome => (L10n.Get("TourBackHomeTitle"), L10n.Get("TourBackHomeBody"),
                    new[] { ("LB", L10n.Get("BackToHome")), ("B", L10n.Get("AlsoWorks")) }),
                TourStop.QuickResume => (L10n.Get("QuickResume"),
                    QuickResumeExplainer(),
                    new[] { ("A", L10n.Get("Next")) }),
                TourStop.GameMenu => (L10n.Get("InGameMenu"),
                    DeviceProfile.IsLivingRoom ? L10n.Format("LivingRoomGameMenuShortcut", MenuButtonName)
                        : L10n.Format("TourGameMenuBody", MenuButton, CommandCenterWhere()),
                    DeviceProfile.IsLivingRoom ? new[] { ("A", L10n.Get("PreviewInGameMenu")) }
                        : new[] { ("⊞", MenuButton), ("A", L10n.Get("AlsoWorksHere")) }),
                TourStop.GameMenuPreview => (L10n.Get("TourGameMenuPreviewTitle"),
                    PowerService.Supported ? L10n.Get("TourGameMenuPreviewBodyPower") : L10n.Get("TourGameMenuPreviewBodyPlain"),
                    new[] { ("A", L10n.Get("Next")) }),
                _ => (L10n.Get("TourDoneTitle"), L10n.Get("TourDoneBody"),
                    new[] { ("A", L10n.Get("StartPlaying")) }),
            };

            int shown = _tourStops.Take(_tourIndex + 1).Count(TourStopApplies);
            int total = _tourStops.Count(s => s is not (TourStop.Options or TourStop.CloseOptions) || hasGame);
            WelcomeTourCount.Text = L10n.Format("TourProgress", Math.Min(shown, total), total);
            WelcomeTourTitle.Text = title;
            WelcomeTourBody.Text = body;
            TourPromptRow.Children.Clear();
            foreach (var (glyph, text) in prompt)
            {
                TourPromptRow.Children.Add(PadPanel.Glyph(glyph));
                TourPromptRow.Children.Add(new TextBlock { Text = text, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            }
            PlaceTourSpotlight();
            _tourPointerStop = -1; // placed by the timer once the overlay has its size
            DebugLogger.Log($"[Onboarding] tour: {stop}");
        }

        /// <summary>The button that opens Scarlett's menu over a game: the Ally's Command Center, the Legion Go's Legion R.</summary>
        private static string MenuButton => LegionModel.Current != null ? "Legion R" : "Command Center";

        /// <summary>Where the Command Center button is on this model, in words.</summary>
        private static string CommandCenterWhere() => AllyModel.Current?.BoardPrefix switch
        {
            "RC73X" or "RC73Y" or AllyModel.XboxAllyX20Board => L10n.Get("CommandCenterRightOfXboxButton"),
            "RC72L" or "RC71L" => L10n.Get("CommandCenterLowerLeftOfScreen"),
            _ => "",
        };

        private string QuickResumeExplainer()
        {
            string where = DockLayout ? L10n.Get("QuickResumeInThePanelOnTheRight")
                : RowLayout ? L10n.Get("QuickResumeAtTheStartOfTheRow") : L10n.Get("QuickResumeInTheStripAboveTheRow");
            return SettingsStore.Data.AutoSuspendOnSwitch
                ? L10n.Format("TourQuickResumeAutoSuspendBody", where)
                : L10n.Format("TourQuickResumeManualBody", where);
        }

        /// <summary>The part of the screen the current stop is about (null: dim everything).</summary>
        private FrameworkElement? TourTarget() => CurrentTourStop switch
        {
            TourStop.Browse => RowHost,
            TourStop.Options => OptionsButton,
            TourStop.CloseOptions or TourStop.CloseSystem => _panels.Count > 0 ? _panels[^1] : null,
            TourStop.System => HeaderPower,
            TourStop.Library => TabStripHost,
            TourStop.BackHome => LibraryView,
            TourStop.QuickResume => DockLayout && QrDock.Visibility == Visibility.Visible ? QrDock
                : QrStripRow.Visibility == Visibility.Visible ? QrStripRow : RowHost,
            _ => null,
        };

        /// <summary>Which presses go through to the launcher at this stop. Everything else waits until the tour is over.</summary>
        private bool TourAllows(PadButton b) => CurrentTourStop switch
        {
            TourStop.Browse => b is PadButton.Left or PadButton.Right,
            TourStop.Options => b is PadButton.Menu,
            TourStop.CloseOptions or TourStop.CloseSystem => b is PadButton.B or PadButton.Up or PadButton.Down,
            TourStop.System => b is PadButton.View,
            TourStop.Library => b is PadButton.RB,
            TourStop.BackHome => b is PadButton.LB or PadButton.B or PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right,
            _ => false,
        };

        /// <summary>True once the launcher is where the current stop asked the user to go.</summary>
        private bool TourStopDone() => CurrentTourStop switch
        {
            TourStop.Browse => _tourMoves >= 2,
            TourStop.Options or TourStop.System => _panels.Count > 0,
            TourStop.CloseOptions or TourStop.CloseSystem => _panels.Count == 0,
            TourStop.Library => _tab == Tab.Library,
            TourStop.BackHome => _tab == Tab.Home,
            TourStop.GameMenu => _tourMenuShowing,
            _ => false,
        };

        private void CheckTourProgress()
        {
            if (!TourActive || !TourStopDone()) return;
            NextTourStop();
        }

        private void NextTourStop()
        {
            if (_tourIndex >= _tourStops.Count - 1) { FinishWelcomeTour(); return; }
            if (CurrentTourStop == TourStop.GameMenuPreview) CloseTourMenu();
            _tourIndex++;
            UiSound.Play(ElementSoundKind.MoveNext);
            EnterTourStop();
        }

        // ── Input ───────────────────────────────────────────────────────

        /// <summary>Called first for every press. Returns true when the tour used the press (the launcher doesn't see it).</summary>
        private bool HandleWelcomeTour(PadButton button)
        {
            if (!TourActive) return false;
            if (button == PadButton.B) _tourSkipSince ??= DateTime.UtcNow;

            var stop = CurrentTourStop;
            if (button == PadButton.A && stop is TourStop.Welcome or TourStop.QuickResume or TourStop.GameMenuPreview or TourStop.Done)
            {
                UiSound.Play(ElementSoundKind.Invoke);
                NextTourStop();
                return true;
            }
            if (button == PadButton.A && stop == TourStop.GameMenu)
            {
                UiSound.Play(ElementSoundKind.Invoke);
                TryOpenTourMenu();
                return true;
            }
            if (!TourAllows(button))
            {
                if (button != PadButton.B) NudgeTour(); // B may be the start of a hold
                return true;
            }

            if (stop == TourStop.Browse) _tourMoves++;
            DispatcherQueue.TryEnqueue(CheckTourProgress); // after the launcher has handled the press
            return false;
        }

        /// <summary>Runs while the tour is up: follows the highlighted element (panels slide in) and times the B hold.</summary>
        private void TourTick()
        {
            if (!TourActive) { _tourTimer?.Stop(); return; }

            if (_tourSkipSince is DateTime since)
            {
                if (!_input.IsHeld(PadButton.B))
                {
                    _tourSkipSince = null;
                    TourSkipBar.Width = 0;
                }
                else
                {
                    double progress = Math.Clamp((DateTime.UtcNow - since) / TourSkipHold, 0, 1);
                    TourSkipBar.Width = progress * ((FrameworkElement)TourSkipBar.Parent).ActualWidth;
                    if (progress >= 1)
                    {
                        DebugLogger.Log($"[Onboarding] tour skipped at {CurrentTourStop}");
                        FinishWelcomeTour();
                        return;
                    }
                }
            }

            CheckTourProgress();
            if (TourActive)
            {
                PlaceTourSpotlight();
                if (_tourPointerStop != _tourIndex) PlaceTourPointer();
                PulseTourPointer();
            }
        }

        /// <summary>A press the tour holds back: flash the prompt so it's clear what to press instead.</summary>
        private async void NudgeTour()
        {
            int token = ++_tourNudge;
            TourPrompt.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
            await System.Threading.Tasks.Task.Delay(220);
            if (token == _tourNudge) TourPrompt.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        }

        // ── Spotlight ───────────────────────────────────────────────────

        private Rect _tourHole = Rect.Empty;

        private void PlaceTourSpotlight()
        {
            double w = WelcomeTour.ActualWidth, h = WelcomeTour.ActualHeight;
            if (w <= 0 || h <= 0) return;

            Rect hole = Rect.Empty;
            if (TourTarget() is { } target && target.Visibility == Visibility.Visible && target.ActualWidth > 0 && target.ActualHeight > 0)
            {
                try
                {
                    var bounds = target.TransformToVisual(WelcomeTour).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
                    const double pad = 10;
                    double x = Math.Max(0, bounds.X - pad), y = Math.Max(0, bounds.Y - pad);
                    hole = new Rect(x, y, Math.Min(w, bounds.Right + pad) - x, Math.Min(h, bounds.Bottom + pad) - y);
                }
                catch (ArgumentException) { } // not in the tree yet
            }

            bool menu = CurrentTourStop == TourStop.GameMenuPreview;
            TourDim.Visibility = menu ? Visibility.Collapsed : Visibility.Visible;
            if (hole != _tourHole || TourDim.Data == null)
            {
                _tourHole = hole;
                var dim = new GeometryGroup { FillRule = FillRule.EvenOdd };
                dim.Children.Add(new RectangleGeometry { Rect = new Rect(0, 0, w, h) });
                if (!hole.IsEmpty) dim.Children.Add(new RectangleGeometry { Rect = hole });
                TourDim.Data = dim;

                TourRing.Visibility = hole.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
                if (!hole.IsEmpty)
                {
                    TourRing.Margin = new Thickness(hole.X, hole.Y, 0, 0);
                    TourRing.Width = hole.Width;
                    TourRing.Height = hole.Height;
                }
            }

            // Keep the card clear of the highlight: below it when the highlight is near the top, above it otherwise.
            bool top = menu || !hole.IsEmpty && hole.Y + hole.Height / 2 > h * 0.55;
            TourCard.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            TourCard.Margin = top ? new Thickness(0, 88, 0, 0) : new Thickness(0, 0, 0, 64);
            if (!hole.IsEmpty && !menu && hole.Height > h * 0.6)
            {
                // A tall panel: sit the card beside it instead.
                bool panelOnLeft = hole.X + hole.Width / 2 < w / 2;
                TourCard.HorizontalAlignment = panelOnLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                TourCard.VerticalAlignment = VerticalAlignment.Center;
                TourCard.Margin = new Thickness(48, 0, 48, 0);
            }
            else TourCard.HorizontalAlignment = HorizontalAlignment.Center;
        }

        // ── Pointing at the physical button ─────────────────────────────

        private Canvas? _tourPointerLayer;
        private FrameworkElement? _tourPointer;
        private Windows.Foundation.Point _tourPointerDirection;
        private int _tourPointerStop = -1;

        /// <summary>
        /// The small button the current stop asks for, by its name in photo-highlights.json. Only these get an arrow: the
        /// face buttons, bumpers and d-pad are easy to find, so those stay as the usual button legends.
        /// </summary>
        private string? TourButton() => CurrentTourStop switch
        {
            TourStop.Options => "Menu",
            TourStop.System => "View",
            TourStop.GameMenu => "CommandCenter",
            _ => null,
        };

        /// <summary>
        /// On a recognized ROG Ally, with Scarlett on its built-in screen, an arrow at the edge of the screen points out
        /// to where the button physically is. The positions come from the same measurements as the controller pictures
        /// (front view: the button and the screen's place on the device), so this works offline too.
        /// </summary>
        private void PlaceTourPointer()
        {
            _tourPointerLayer ??= AddTourPointerLayer();
            if (_tourPointerStop == _tourIndex) return;
            _tourPointerLayer.Children.Clear();
            _tourPointer = null;

            double w = WelcomeTour.ActualWidth, h = WelcomeTour.ActualHeight;
            if (w <= 0 || h <= 0) return;
            _tourPointerStop = _tourIndex;
            if (h <= w * 0.4 || h > w) return; // landscape only
            if (AllyModel.Current?.BoardPrefix is not { } board || TourButton() is not { } name) return;
            if (DevicePhotos.Info(board, "front") is not { } front || !front.TryGetProperty("screen", out var screen)
                || !front.TryGetProperty("buttons", out var buttons)) return;
            if (!BuiltInDisplay.Contains(App.MainHwnd)) return;

            double sx = screen[0].GetDouble(), sy = screen[1].GetDouble(), sw = screen[2].GetDouble(), sh = screen[3].GetDouble();
            double bx, by;
            if (name is "LB" or "RB")
            {
                // The bumpers are on the device's top edge, above its corners.
                bx = name == "LB" ? sx - sw * 0.12 : sx + sw * 1.12;
                by = sy - sh * 0.35;
            }
            else if (name == "DPad" && buttons.TryGetProperty("DPadLeft", out var left) && buttons.TryGetProperty("DPadRight", out var right))
            {
                bx = (left[0].GetDouble() + right[0].GetDouble()) / 2;
                by = (left[1].GetDouble() + right[1].GetDouble()) / 2;
            }
            else if (buttons.TryGetProperty(name, out var b))
            {
                bx = b[0].GetDouble();
                by = b[1].GetDouble();
            }
            else return;

            // Into window coordinates (the window is the screen), then to the nearest point on the edge.
            double px = (bx - sx) / sw * w, py = (by - sy) / sh * h;
            double ex = Math.Clamp(px, 0, w), ey = Math.Clamp(py, 0, h);
            double dx = px - ex, dy = py - ey, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1) return; // on the screen itself: nothing to point at
            dx /= length; dy /= length;
            _tourPointerDirection = new Windows.Foundation.Point(dx, dy);

            const double arrowSize = 44, badgeSize = 54, inset = 40; // room for the pulse
            double ax = Math.Clamp(ex - dx * inset, inset, w - inset), ay = Math.Clamp(ey - dy * inset, inset, h - inset);
            double bcx = ax - dx * (arrowSize / 2 + badgeSize / 2 + 4), bcy = ay - dy * (arrowSize / 2 + badgeSize / 2 + 4);

            var pointer = new Canvas { IsHitTestVisible = false };
            var arrow = new FontIcon
            {
                Glyph = "\uE72A", // Forward
                FontSize = arrowSize,
                Width = arrowSize, Height = arrowSize,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = Math.Atan2(dy, dx) * 180 / Math.PI },
            };
            Canvas.SetLeft(arrow, ax - arrowSize / 2);
            Canvas.SetTop(arrow, ay - arrowSize / 2);
            var badge = new Border
            {
                Width = badgeSize, Height = badgeSize,
                CornerRadius = new CornerRadius(badgeSize / 2),
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xF0, 0x10, 0x14, 0x12)),
                Child = new Viewbox { Width = 30, Height = 30, Child = PadPanel.Glyph(PointerGlyph(name)) },
            };
            Canvas.SetLeft(badge, bcx - badgeSize / 2);
            Canvas.SetTop(badge, bcy - badgeSize / 2);
            pointer.Children.Add(badge);
            pointer.Children.Add(arrow);
            _tourPointerLayer.Children.Add(pointer);
            _tourPointer = pointer;
        }

        private static string PointerGlyph(string button) => button switch
        {
            "DPad" => "◂ ▸",
            "Menu" => "≡",
            "View" => "⧉",
            "CommandCenter" => "⊞",
            _ => button,
        };

        private Canvas AddTourPointerLayer()
        {
            var layer = new Canvas { IsHitTestVisible = false };
            WelcomeTour.Children.Add(layer);
            return layer;
        }

        /// <summary>A slow nudge toward the button, from the tour's timer.</summary>
        private void PulseTourPointer()
        {
            if (_tourPointer == null) return;
            double t = DateTime.UtcNow.TimeOfDay.TotalSeconds;
            float push = (float)((1 - Math.Cos(t * Math.PI * 2 / 1.1)) * 6);
            _tourPointer.Translation = new System.Numerics.Vector3((float)_tourPointerDirection.X * push, (float)_tourPointerDirection.Y * push, 0);
        }

        // ── In-game menu preview ────────────────────────────────────────

        /// <summary>The Command Center button while the tour asks for it: show the real in-game menu with a sample game.</summary>
        internal bool TryOpenTourMenu()
        {
            if (!TourActive || !CanShowTourMenu || _menuOpen) return false;
            if (CurrentTourStop == TourStop.GameMenuPreview)
            {
                NextTourStop(); // pressed again: close it
                return true;
            }
            if (CurrentTourStop != TourStop.GameMenu) return false;

            // Reuse the real Game tab in a read-only host. No game window, game timer or hardware actions are involved.
            CloseAllPanels();
            _tourMenuShowing = true;
            _menuGame = new Game { Key = "tour:trailbound", Name = "Trailbound", Source = GameSource.Steam };
            _menuTab = 0;
            _menuFocus = 0;
            _menuState = null;
            BuildGameMenu(WelcomeTourMenuHost);
            CheckTourProgress();
            return true;
        }

        private void CloseTourMenu()
        {
            if (!_tourMenuShowing) return;
            WelcomeTourMenuHost.Child = null;
            _tourMenuShowing = false;
            _menuGame = null;
            _menuVisuals = null;
            _menuBody = null;
            _menuItems.Clear();
            _menuTabEls.Clear();
        }

        // ── End ─────────────────────────────────────────────────────────

        private void WelcomeTourSkip_Click(object sender, RoutedEventArgs e) => FinishWelcomeTour();

        /// <summary>Take the tour off screen without finishing it (the launcher went away); it starts over next time.</summary>
        private void HideWelcomeTour()
        {
            CloseTourMenu();
            _tourTimer?.Stop();
            _tourSkipSince = null;
            TourSkipBar.Width = 0;
            WelcomeTour.Visibility = Visibility.Collapsed;
        }

        private void FinishWelcomeTour()
        {
            HideWelcomeTour();
            CloseAllPanels();
            SettingsStore.Data.WelcomeTourCompleted = true;
            SettingsStore.Save();
            if (_tab != Tab.Home) ShowTab(Tab.Home);
            Focus(FocusState.Programmatic);
            DebugLogger.Log("[Onboarding] tour finished");
            if (_addEmulatedAfterTour)
            {
                _addEmulatedAfterTour = false;
                OpenAddEmulatedGames();
            }
        }
    }
}
