using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Windows.UI;

namespace Scarlett.Pages
{
    /// <summary>
    /// The in-game menu: the Command Center button opens it full screen over a running game (design C).
    /// Games are held in place while the overlay is open. Games that cannot be frozen use Escape to pause.
    /// Tabs: Game (resume, home, close, screenshot, widget), Performance, Display, System. Settings go
    /// through the same commands as the Game Bar widget (CommandCenterBridge).
    /// </summary>
    public sealed partial class ShellPage
    {
        private sealed class MenuItem
        {
            public Border El = null!;
            public int Row, Col;
            public Action? Activate;
            public Action<int>? Adjust;
            public Action<JsonObject>? Update;
            /// <summary>Y: close (for a suspended game's card).</summary>
            public Action? Close;
            /// <summary>X: force close (for a suspended game's card), after a confirmation.</summary>
            public SuspendedGame? Suspended;
        }

        internal static readonly string[] MenuTabs = { "Game", "Performance", "Display", "System", "Controller", "Plugins" };
        private static readonly (string Id, int Watts, string Label)[] MenuModes = { ("windows", 0, "Windows"), ("silent", 13, "Silent"), ("perf", 17, "Performance"), ("turbo", 25, "Turbo"), ("manual", -1, "Manual") };
        private static readonly (string Id, string Label)[] MenuOverlayStyles = { ("off", "Off"), ("minimal", "Minimal"), ("row", "Row"), ("compact", "Compact"), ("full", "Full") };
        private static readonly (string Id, string Label)[] MenuOverlayPos = { ("top-left", "Top left"), ("top", "Top"), ("top-right", "Top right"), ("bottom-left", "Bottom left"), ("bottom-right", "Bottom right") };

        private bool _menuOpen;
        private Game? _menuGame;
        private IntPtr _menuHwnd;
        private bool _menuPaused;
        private int _menuTab;
        private int _menuFocus;
        private readonly List<MenuItem> _menuItems = new();
        private JsonObject? _menuState;
        private DispatcherQueueTimer? _menuTimer;
        private TextBlock? _menuStatus;
        private TextBlock? _menuPauseLabel;
        private FontIcon? _menuPauseIcon;
        private OverlayPlugin[] _pinnedMenuPlugins = Array.Empty<OverlayPlugin>();
        private int MenuTabCount => MenuTabs.Length + _pinnedMenuPlugins.Length;

        private readonly List<Border> _menuTabEls = new();
        private Grid? _menuBody;
        private string _menuClose = "";          // "" / ask / closing
        private DateTime _menuCloseAt;
        private Border? _menuDialog;
        private DateTime _menuLocalAt;
        private SuspendedGame? _menuKill;   // waiting for A / B on "force close this suspended game?"
        private Border? _menuModeChip;
        // Gameplay clips on the Switch to cards: the highlighted card plays its clip.
        private readonly Dictionary<Border, (ImageBrush Brush, ClipSheet Sheet)> _menuSheets = new();
        private SheetPlayer? _sheetPlayer;
        private Border? _menuHud;
        private StackPanel? _menuList;              // the settings tabs' list
        private FrameworkElement? _menuCloseHint;   // "Y  Close suspended game": shown on a suspended game's card
        private DispatcherQueueTimer? _menuHudTimer;

        public bool GameMenuOpen => _menuOpen;

        // Dropdown (resolution, refresh rate…): a list over the menu; Up / Down, A picks, B closes.
        private List<(string Label, bool Current, Action Pick)>? _picker;
        private int _pickerIndex;
        private Border? _pickerEl;
        private StackPanel? _pickerList;
        private Action? _pickerDismissed;

        private void OpenPicker(string title, List<(string Label, bool Current, Action Pick)> options, Action? dismissed = null)
        {
            if (options.Count == 0) return;
            _picker = options;
            _pickerDismissed = dismissed;
            _pickerIndex = Math.Max(0, options.FindIndex(o => o.Current));
            _pickerList = new StackPanel { Spacing = 4 };
            var panel = new StackPanel { Spacing = 14 };
            panel.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
            // The list takes what the screen leaves after the title, the hints and a margin.
            double room = GameMenuOverlay.ActualHeight > 0 ? GameMenuOverlay.ActualHeight - 160 : 560;
            panel.Children.Add(new ScrollViewer { Content = _pickerList, MaxHeight = Math.Clamp(room, 120, 560), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, HorizontalAlignment = HorizontalAlignment.Right, Children = {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { KeyGlyph("A"), new TextBlock { Text = L10n.Get("Choose"), FontSize = 14, Foreground = Brush(0xFF, 0xA3, 0xAB, 0xA6), VerticalAlignment = VerticalAlignment.Center } } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { KeyGlyph("B"), new TextBlock { Text = L10n.Get("Cancel"), FontSize = 14, Foreground = Brush(0xFF, 0xA3, 0xAB, 0xA6), VerticalAlignment = VerticalAlignment.Center } } } } });
            var box = new Border
            {
                Width = 520, Background = Brush(0xFF, 0x23, 0x26, 0x25), BorderBrush = Brush(0x1A, 0xFF, 0xFF, 0xFF), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16), Padding = new Thickness(26, 22, 26, 20), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = panel,
            };
            var scrim = new Grid { Background = Brush(0x99, 0, 0, 0) };
            scrim.Tapped += (_, e) => { if (ReferenceEquals(e.OriginalSource, scrim)) ClosePicker(); };
            scrim.Children.Add(box);
            _pickerEl = new Border { Child = scrim };
            GameMenuOverlay.Children.Add(_pickerEl);
            DrawPicker();
            UiSound.Play(ElementSoundKind.Show);
        }

        private void DrawPicker()
        {
            if (_picker == null || _pickerList == null) return;
            _pickerList.Children.Clear();
            for (int i = 0; i < _picker.Count; i++)
            {
                var o = _picker[i];
                bool focus = i == _pickerIndex;
                var g = new Grid();
                g.Children.Add(new TextBlock { Text = o.Label, FontSize = 17, FontWeight = o.Current ? FontWeights.Bold : FontWeights.Normal, Foreground = focus ? Appearance.ButtonText(0xFF111111) : Brush(0xFF, 0xEC, 0xEE, 0xED) });
                if (o.Current) g.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Right, Foreground = focus ? Appearance.ButtonText(0xFF111111) : Brush(0xFF, 0x84, 0xE0, 0x8C) });
                var row = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(16, 11, 16, 11), Background = focus ? Appearance.Brush(ThemeRole.Button, 0xFFFFFFFF) : Brush(0x0F, 0xFF, 0xFF, 0xFF), Child = g };
                int idx = i;
                row.Tapped += (_, _) => { _pickerIndex = idx; PickerInput(PadButton.A); };
                _pickerList.Children.Add(row);
                if (focus) row.Loaded += (_, _) => row.StartBringIntoView();
            }
        }

        private void ClosePicker(bool dismissed = true)
        {
            if (_pickerEl != null) GameMenuOverlay.Children.Remove(_pickerEl);
            _picker = null; _pickerEl = null; _pickerList = null;
            var onDismiss = _pickerDismissed;
            _pickerDismissed = null;
            if (dismissed) onDismiss?.Invoke();
        }

        private void PickerInput(PadButton b)
        {
            if (_picker == null) return;
            switch (b)
            {
                case PadButton.Up when _pickerIndex > 0: _pickerIndex--; DrawPicker(); UiSound.Play(ElementSoundKind.Focus); break;
                case PadButton.Down when _pickerIndex < _picker.Count - 1: _pickerIndex++; DrawPicker(); UiSound.Play(ElementSoundKind.Focus); break;
                case PadButton.A: { var pick = _picker[_pickerIndex].Pick; ClosePicker(dismissed: false); pick(); UiSound.Play(ElementSoundKind.Invoke); break; }
                case PadButton.B: ClosePicker(); UiSound.Play(ElementSoundKind.GoBack); break;
            }
        }

        private readonly Grid GameMenuOverlay = new()
        {
            Background = new SolidColorBrush(Colors.Transparent),
            RequestedTheme = ElementTheme.Dark,
            IsTabStop = true,
        };
        private GameSurfaceWindow? _menuWindow;
        private bool _menuInShell;
        private Grid? _menuVisuals;
        private IDisposable? _menuFreeze;
        private bool _menuResuming;
        private static readonly TimeSpan MenuFade = TimeSpan.FromMilliseconds(200);
        /// <summary>How much the softened copy of the game covers it behind the menu (0 = sharp game, 1 = fully soft).</summary>
        private const double MenuBlurAmount = 1.0;

        internal void OpenQuickAccess(IntPtr previousWindow) =>
            OpenGameMenu(null, previousWindow, paused: false, allowFreeze: false, preferKeyboard: true);

        internal void OpenGameMenu(Game? g, IntPtr hwnd, bool paused, bool allowFreeze, bool preferKeyboard)
        {
            HideWelcomeTour();
            CloseAllPanels();
            _menuGame = g;
            _menuHwnd = hwnd;
            _menuPaused = paused;
            _menuTab = g == null ? 3 : 0;
            _menuFocus = 0;
            _menuClose = "";
            _menuState = null;
            _menuOpen = true;
            GameControllerMapping.MenuContextChanged();
            RefreshPresentation();
            ClipRecorder.MenuOver = true; // the menu is drawn over the game, which stays in front
            try
            {
                BuildGameMenu();
                // Leave the game selected in Xbox mode so the shell keeps presenting it.
                if (preferKeyboard || !TryShowMenuOverGame(hwnd))
                {
                    ShowMenuInShell();
                }
                _ = PresentMenuAsync(_menuVisuals!, hwnd, allowFreeze);
                _menuTimer ??= CreateMenuTimer();
                _menuTimer.Start();
                RefreshMenuState();
                UiSound.Play(ElementSoundKind.Show);
                DebugLogger.Log($"[GameMenu] opened for {g?.Name ?? "Quick Access"} (paused={paused})");
            }
            catch
            {
                HideGameMenu();
                throw;
            }
        }

        private bool TryShowMenuOverGame(IntPtr hwnd)
        {
            try
            {
                if (_menuWindow == null)
                {
                    _menuWindow = new GameSurfaceWindow();
                    GameMenuOverlay.KeyDown += OnMenuKeyDown;
                }
                Root.Children.Remove(Toast);
                GameMenuOverlay.Children.Add(Toast);
                _menuWindow.Content = GameMenuOverlay;
                _menuWindow.ShowOver(hwnd);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[GameMenu] overlay host unavailable: {ex.Message}");
                return false;
            }
        }

        private async Task PresentMenuAsync(Grid visuals, IntPtr gameWindow, bool allowFreeze)
        {
            await Task.Delay(75);
            if (_menuVisuals != visuals || _menuResuming) return;
            if (!_menuInShell)
            {
                bool visible = _menuWindow?.IsOnScreen == true && visuals.ActualWidth > 0;
                DebugLogger.Log($"[GameMenu] native overlay visible={visible} width={visuals.ActualWidth:0}");
                if (allowFreeze && visible && GameSession.IsForeground(gameWindow))
                    _menuFreeze = GameSession.TryFreezeWindow(gameWindow);
                if (!visible || (allowFreeze && _menuFreeze == null))
                {
                    ShowMenuInShell();
                    await Task.Delay(125);
                    if (_menuVisuals != visuals || _menuResuming) return;
                }
                else
                {
                    RefreshPresentation();
                }
            }
            if (allowFreeze && MenuOwnsFocus)
                _menuFreeze ??= GameSession.TryFreezeWindow(gameWindow);
            RefreshMenuPauseStatus();
            visuals.Opacity = 1;
            DebugLogger.Log($"[GameMenu] host={(_menuInShell ? "shell" : "overlay")}, frozen={_menuFreeze != null}");
        }

        private bool MenuGamePaused => _tourMenuShowing || _menuPaused || _menuFreeze != null;

        private void RefreshMenuPauseStatus()
        {
            if (_menuPauseIcon != null) _menuPauseIcon.Glyph = MenuGamePaused ? "\uE769" : "\uE768";
            if (_menuPauseLabel != null) _menuPauseLabel.Text = _menuGame == null && !_tourMenuShowing ? "Quick Access" : MenuGamePaused ? "Paused" : "Running";
            ApplyMenuState();
        }

        private bool MenuOwnsFocus => _menuInShell
            ? GameSession.IsForeground(App.MainHwnd)
            : _menuWindow?.IsOnScreen == true && GameSession.IsForeground(_menuHwnd);

        private void OnMenuKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (!_menuInShell) OnKeyDown(sender, e);
        }

        private void ShowMenuInShell()
        {
            if (_menuWindow != null)
            {
                _menuWindow.Hide();
                _menuWindow.Content = null;
            }
            _menuInShell = true;
            RefreshPresentation();
            GameMenuOverlay.Background = Brush(0xFF, 0x0D, 0x0F, 0x0E);
            GameMenuOverlay.Children.Remove(Toast);
            Root.Children.Remove(Toast);
            Root.Children.Add(GameMenuOverlay);
            Root.Children.Add(Toast);
            LaunchMonitor.BringToFront(App.MainHwnd);
            if (!GameSession.IsForeground(App.MainHwnd)) App.ForceForeground();
            GameMenuOverlay.Focus(FocusState.Programmatic);
        }

        internal void CloseGameMenuWindow()
        {
            if (_menuOpen) HideGameMenu();
            _menuWindow?.Dispose();
            _menuWindow = null;
        }

        private DispatcherQueueTimer CreateMenuTimer()
        {
            var t = DispatcherQueue.CreateTimer();
            t.Interval = TimeSpan.FromSeconds(1);
            t.Tick += (_, _) =>
            {
                if (_menuFreeze != null && !MenuOwnsFocus && !_menuResuming)
                {
                    _pausedKey = _menuPaused ? _menuGame?.Key : null;
                    HideGameMenu();
                    return;
                }
                RefreshMenuState();
                MenuCloseTick();
            };
            return t;
        }

        private (Game? Game, bool Paused) CloseMenuForSleep()
        {
            if (!_menuOpen) return (null, false);
            var game = _menuGame;
            bool paused = _menuPaused;
            HideGameMenu();
            return (game, paused);
        }

        private void HideGameMenu()
        {
            ClipRecorder.MenuOver = false;
            OverlayService.HideForMenu(false);
            if (_menuInShell)
            {
                Root.Children.Remove(GameMenuOverlay);
                GameMenuOverlay.Background = Brush(0, 0, 0, 0);
                _menuInShell = false;
            }
            else
            {
                _menuWindow?.Hide();
            }
            ThawMenuGame();
            StopClip();
            CloseAllPanels();
            ClosePicker();
            _menuOpen = false;
            GameControllerMapping.MenuContextChanged();
            RefreshPresentation();
            _menuTimer?.Stop();
            GameMenuOverlay.Children.Remove(Toast);
            if (!Root.Children.Contains(Toast)) Root.Children.Add(Toast);
            GameMenuOverlay.Children.Clear();
            _menuVisuals = null;
            _menuItems.Clear();
        }

        private void ThawMenuGame()
        {
            _menuFreeze?.Dispose();
            _menuFreeze = null;
        }

        private string? SuspendMenuGame(Game game)
        {
            bool wasFrozen = _menuFreeze != null;
            ThawMenuGame();
            var error = QuickResume.Suspend(game, _menuPaused);
            if (error != null && wasFrozen) _menuFreeze = GameSession.TryFreezeWindow(_menuHwnd);
            return error;
        }

        /// <summary>Back to the game: give it the screen again and unpause it.</summary>
        public async void ResumeFromMenu(bool unpause = true) => await ResumeFromMenuAsync(unpause);

        private async Task ResumeFromMenuAsync(bool unpause = true)
        {
            if (!_menuOpen || _menuResuming) return;
            _menuResuming = true;
            try
            {
                var hwnd = _menuHwnd;
                bool press = unpause && _menuPaused;
                if (unpause && _menuVisuals != null)
                {
                    _menuVisuals.Opacity = 0;
                    await Task.Delay(MenuFade);
                }
                if (!_menuOpen) return;
                if (!LaunchMonitor.IsAlive(hwnd) && _menuGame != null) hwnd = GameSession.MainWindow(_menuGame);
                if (_menuInShell && hwnd != IntPtr.Zero)
                {
                    ThawMenuGame();
                    LaunchMonitor.BringToFront(hwnd);
                }
                HideGameMenu();
                if (hwnd == IntPtr.Zero) return;
                LaunchMonitor.BringToFront(hwnd);
                if (press)
                {
                    await Task.Delay(150);
                    if (GameSession.IsForeground(hwnd)) await Task.Run(() => GameSession.TapKey(GameSession.VkEscape));
                }
            }
            finally { _menuResuming = false; }
        }

        private void MenuGoHome()
        {
            _pausedKey = _menuPaused ? _menuGame?.Key : null; // Return to game presses Esc again
            ReturnHomeFromGameMenu();
        }

        private void ReturnHomeFromGameMenu()
        {
            HideGameMenu();
            GoTo("home");
            LaunchMonitor.BringToFront(App.MainHwnd);
            if (!GameSession.IsForeground(App.MainHwnd)) App.ForceForeground();
        }

        private void MenuScreenshot()
        {
            ResumeFromMenu();
            _ = Task.Delay(700).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
                CommandCenterBridge.Run(new JsonObject { ["t"] = "action", ["name"] = "screenshot" })));
        }

        /// <summary>Suspend: the game stays paused, is frozen and paged out, and Scarlett goes to Home.</summary>
        private void MenuSuspend()
        {
            var g = _menuGame;
            if (g == null) return;
            var error = SuspendMenuGame(g);
            if (error != null) { ShowToast("Can't suspend: " + error, ms: 4500); return; }
            var freed = QuickResume.Games.FirstOrDefault(x => x.Key == g.Key)?.FreedBytes ?? 0;
            ReturnHomeFromGameMenu();
            RefreshQuickResumeUi();
            FocusLastQuickResume();
            ShowToast($"{g.Name} suspended" + (freed > 0 ? $" · {freed / 1073741824.0:0.0} GB of memory freed" : ""), ms: 3500);
        }

        /// <summary>Resume another game, following the user's automatic suspension preference.</summary>
        private async void MenuSwitchTo(string key)
        {
            var g = _menuGame;
            if (g != null && !QuickResume.IsSuspended(g.Key))
            {
                if (SettingsStore.Data.AutoSuspendOnSwitch)
                {
                    var error = SuspendMenuGame(g);
                    if (error != null) { ShowToast("Can't suspend " + g.Name + ": " + error, ms: 4500); return; }
                }
                else if (_menuPaused) _pausedKey = g.Key;
            }
            HideGameMenu();
            var next = LibraryService.Games.FirstOrDefault(x => x.Key == key);
            if (next != null)
            {
                ShowResumeTransition(next);
                LaunchMonitor.BringToFront(App.MainHwnd);
            }
            await QuickResume.ResumeAsync(key, ResumeTransitionTime);
            HideResumeTransition(delayMs: 600);
        }

        private async Task ResumeSuspendedAsync(Game g)
        {
            CloseLaunch();
            ShowResumeTransition(g);
            var ms = await QuickResume.ResumeAsync(g.Key, ResumeTransitionTime);
            HideResumeTransition(delayMs: ms == null ? 0 : 600);
            if (ms == null) ShowToast("Couldn't bring " + g.Name + " back");
        }

        private async void OpenLosslessScaling()
        {
            if (!PluginCatalogue.Active().Any(p => p.Permission == "lossless-scaling.open")) return;
            await ResumeFromMenuAsync();
            try
            {
                if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("steam://run/993090")))
                    DebugLogger.Log("[Plugins] Steam could not open Lossless Scaling");
            }
            catch (Exception ex) { DebugLogger.Log($"[Plugins] Lossless Scaling launch failed: {ex.Message}"); }
        }

        // ── Closing the game ────────────────────────────────────────────

        private void MenuAskClose()
        {
            _menuClose = "ask";
            ShowMenuDialog();
        }

        private void MenuStartClose()
        {
            if (_menuGame == null) return;
            _menuClose = "closing";
            _menuCloseAt = DateTime.UtcNow;
            ThawMenuGame();
            GameSession.RequestClose(_menuGame);
            ShowMenuDialog();
        }

        private void MenuCloseTick()
        {
            if (_menuClose != "closing" || _menuGame == null) return;
            if (!GameSession.IsRunning(_menuGame))
            {
                var name = _menuGame.Name;
                _menuClose = "";
                ReturnHomeFromGameMenu();
                ShowToast(name + " closed");
                return;
            }
            ShowMenuDialog();
        }

        private void MenuForceClose()
        {
            if (_menuGame == null) return;
            var name = _menuGame.Name;
            GameSession.ForceClose(_menuGame);
            _menuClose = "";
            ReturnHomeFromGameMenu();
            ShowToast(name + " closed");
        }

        /// <summary>The game may be showing its own "quit?" question: show it.</summary>
        private void MenuShowGame() => ResumeFromMenu(unpause: false);

        private void ShowMenuDialog()
        {
            if (_menuDialog != null) GameMenuOverlay.Children.Remove(_menuDialog);
            _menuDialog = null;
            if (_menuClose == "") return;
            bool slow = _menuClose == "closing" && DateTime.UtcNow - _menuCloseAt > TimeSpan.FromSeconds(4);
            string title = _menuClose == "ask" ? $"Close {_menuGame?.Name}?" : slow ? "Still closing…" : $"Closing {_menuGame?.Name}…";
            string text = _menuClose == "ask"
                ? "The game closes right away. Anything since your last save is lost, so save in the game first if you can."
                : slow ? "The game hasn't exited yet. It may be saving, or waiting for you to confirm in its own menu (Show game). Force close ends it right away; unsaved progress is lost."
                       : "Waiting for the game to save and exit.";
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
            if (_menuClose == "ask") { buttons.Children.Add(DialogButton("A", "Close game", true, Color.FromArgb(255, 0xEF, 0x44, 0x44))); buttons.Children.Add(DialogButton("B", "Cancel", false)); }
            else if (slow)
            {
                buttons.Children.Add(DialogButton("Y", "Force close", true, Color.FromArgb(255, 0xEF, 0x44, 0x44)));
                buttons.Children.Add(DialogButton("X", "Show game", false));
                buttons.Children.Add(DialogButton("B", "Keep waiting", false));
            }
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.WrapWholeWords });
            panel.Children.Add(new TextBlock { Text = text, FontSize = 15, Foreground = Brush(0xFF, 0xC4, 0xCA, 0xC6), TextWrapping = TextWrapping.WrapWholeWords, LineHeight = 22 });
            if (_menuClose == "closing") panel.Children.Add(new ProgressBar { IsIndeterminate = true, Foreground = Brush(0xFF, 0x84, 0xE0, 0x8C) });
            panel.Children.Add(buttons);
            _menuDialog = new Border
            {
                Background = Brush(0xFF, 0x23, 0x26, 0x25), BorderBrush = Brush(0x1A, 0xFF, 0xFF, 0xFF), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16), Padding = new Thickness(30, 26, 30, 26), Width = 620,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = panel,
            };
            var scrim = new Grid { Background = Brush(0x99, 0, 0, 0) };
            scrim.Children.Add(_menuDialog);
            _menuDialog = new Border { Child = scrim };
            GameMenuOverlay.Children.Add(_menuDialog);
        }

        private Border? _killDialog;

        /// <summary>"Force close …?" over the menu (A closes, B cancels).</summary>
        private void ShowKillDialog()
        {
            if (_killDialog != null) GameMenuOverlay.Children.Remove(_killDialog);
            _killDialog = null;
            if (_menuKill == null) return;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
            buttons.Children.Add(DialogButton("A", "Close game", true, Color.FromArgb(255, 0xEF, 0x44, 0x44)));
            buttons.Children.Add(DialogButton("B", "Cancel", false));
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = L10n.Format("Close0", _menuKill.Name), FontSize = 24, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.WrapWholeWords });
            panel.Children.Add(new TextBlock { Text = L10n.Get("GameClosesRightAwayAnythingSince"), FontSize = 15, Foreground = Brush(0xFF, 0xC4, 0xCA, 0xC6), TextWrapping = TextWrapping.WrapWholeWords, LineHeight = 22 });
            panel.Children.Add(buttons);
            var box = new Border
            {
                Background = Brush(0xFF, 0x23, 0x26, 0x25), BorderBrush = Brush(0x1A, 0xFF, 0xFF, 0xFF), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16), Padding = new Thickness(30, 26, 30, 26), Width = 560,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = panel,
            };
            var scrim = new Grid { Background = Brush(0x99, 0, 0, 0) };
            scrim.Children.Add(box);
            _killDialog = new Border { Child = scrim };
            GameMenuOverlay.Children.Add(_killDialog);
        }

        private Border DialogButton(string key, string label, bool primary, Color? color = null)
        {
            var bg = color is Color c ? new SolidColorBrush(c) : primary ? Appearance.Brush(ThemeRole.Button, 0xFFFFFFFF) : Brush(0x1A, 0xFF, 0xFF, 0xFF);
            var fg = primary && color == null ? Appearance.ButtonText(0xFF111111) : Brush(0xFF, 0xFF, 0xFF, 0xFF);
            return new Border
            {
                Background = bg, CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 10, 18, 10),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { KeyGlyph(key, fg), new TextBlock { Text = label, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = fg, VerticalAlignment = VerticalAlignment.Center } } },
            };
        }

        // ── Input ───────────────────────────────────────────────────────

        private void GameMenuInput(PadButton b)
        {
            if (_menuResuming) return;
            if (_picker != null) { PickerInput(b); return; }
            if (_menuKill != null)
            {
                var entry = _menuKill;
                if (b == PadButton.A)
                {
                    _menuKill = null;
                    QuickResume.ForceCloseSuspended(entry);
                    ShowToast(entry.Name + " was closed");
                    FillMenuBody();
                }
                else if (b == PadButton.B) _menuKill = null;
                if (_menuKill == null) ShowKillDialog();
                return;
            }
            if (_menuClose == "ask")
            {
                // Close ends the game right away (asking it to quit could leave it half-closed with no window).
                if (b == PadButton.A) MenuForceClose();
                else if (b == PadButton.B) { _menuClose = ""; ShowMenuDialog(); }
                return;
            }
            if (_menuClose == "closing")
            {
                bool slow = DateTime.UtcNow - _menuCloseAt > TimeSpan.FromSeconds(4);
                if (slow && b == PadButton.Y) MenuForceClose();
                else if (slow && b == PadButton.X) { _menuClose = ""; MenuShowGame(); }
                else if (b == PadButton.B && slow) { _menuCloseAt = DateTime.UtcNow; ShowMenuDialog(); }
                return;
            }
            switch (b)
            {
                case PadButton.LT: if (PowerService.Supported) StepPowerMode(-1); return;
                case PadButton.RT: if (PowerService.Supported) StepPowerMode(+1); return;
                case PadButton.B: ResumeFromMenu(); return;
                case PadButton.LB: SetMenuTab((_menuTab + MenuTabCount - 1) % MenuTabCount); return;
                case PadButton.RB: SetMenuTab((_menuTab + 1) % MenuTabCount); return;
            }
            if (_menuItems.Count == 0) return;
            var cur = _menuItems[Math.Clamp(_menuFocus, 0, _menuItems.Count - 1)];
            switch (b)
            {
                case PadButton.Y when cur.Close != null:
                    cur.Close();
                    return;
                case PadButton.X when cur.Suspended != null:
                    _menuKill = cur.Suspended;
                    ShowKillDialog();
                    return;
                case PadButton.A:
                    if (cur.Activate != null) cur.Activate();
                    else cur.Adjust?.Invoke(+1);
                    UiSound.Play(ElementSoundKind.Invoke);
                    return;
                case PadButton.Left or PadButton.Right:
                {
                    int dir = b == PadButton.Right ? 1 : -1;
                    if (cur.Adjust != null) { cur.Adjust(dir); UiSound.Play(ElementSoundKind.Focus); return; }
                    MoveSpatial(dir, 0);
                    return;
                }
                case PadButton.Up: MoveSpatial(0, -1); return;
                case PadButton.Down: MoveSpatial(0, 1); return;
            }
        }

        /// <summary>
        /// Move focus to the nearest item in that direction on screen (so Down always goes down, whatever
        /// the layout): candidates must lie in the direction; the score favours staying in line.
        /// </summary>
        private void MoveSpatial(int dx, int dy)
        {
            if (_menuItems.Count == 0) return;
            Windows.Foundation.Rect Bounds(Border el)
            {
                try { return el.TransformToVisual(GameMenuOverlay).TransformBounds(new Windows.Foundation.Rect(0, 0, el.ActualWidth, el.ActualHeight)); }
                catch { return new Windows.Foundation.Rect(); }
            }
            var from = Bounds(_menuItems[_menuFocus].El);
            double cx = from.X + from.Width / 2, cy = from.Y + from.Height / 2;
            int best = -1;
            double bestScore = double.MaxValue;
            for (int i = 0; i < _menuItems.Count; i++)
            {
                if (i == _menuFocus || _menuItems[i].El.ActualWidth <= 0) continue;
                var r = Bounds(_menuItems[i].El);
                double ox = r.X + r.Width / 2, oy = r.Y + r.Height / 2;
                double primary, secondary;
                if (dy != 0)
                {
                    // Must be past the current item's edge in that direction.
                    if (dy > 0 ? r.Top < from.Bottom - 4 : r.Bottom > from.Top + 4) continue;
                    primary = Math.Abs(oy - cy);
                    // Overlapping horizontally counts as "in line".
                    secondary = Math.Max(0, Math.Max(r.Left - from.Right, from.Left - r.Right));
                }
                else
                {
                    if (dx > 0 ? r.Left < from.Right - 4 : r.Right > from.Left + 4) continue;
                    primary = Math.Abs(ox - cx);
                    secondary = Math.Max(0, Math.Max(r.Top - from.Bottom, from.Top - r.Bottom));
                }
                double score = primary + secondary * 3;
                if (score < bestScore) { bestScore = score; best = i; }
            }
            if (best >= 0) MoveMenuFocus(best);
        }

        private void MoveMenuFocus(int index)
        {
            _menuFocus = index;
            UpdateMenuFocus();
            UiSound.Play(ElementSoundKind.Focus);
            var el = _menuItems[index].El;
            el.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = true });
        }

        private void UpdateMenuFocus()
        {
            for (int i = 0; i < _menuItems.Count; i++)
            {
                bool on = i == _menuFocus;
                if (_menuItems[i].El.Tag is "grow")
                {
                    _menuItems[i].El.Scale = on ? new System.Numerics.Vector3(1.12f, 1.12f, 1) : System.Numerics.Vector3.One;
                    Canvas.SetZIndex(_menuItems[i].El, on ? 1 : 0);
                }
                // White ring, or green on white buttons (a white ring wouldn't show there).
                bool white = _menuItems[i].El.Background is SolidColorBrush sb && sb.Color.R == 0xFF && sb.Color.G == 0xFF && sb.Color.A == 0xFF;
                _menuItems[i].El.BorderBrush = !on ? Brush(0, 0, 0, 0) : Appearance.Brush(ThemeRole.Focus, white ? 0xFF84E08C : 0xFFFFFFFF);
            }
            if (_menuCloseHint != null)
                _menuCloseHint.Visibility = _menuFocus >= 0 && _menuFocus < _menuItems.Count && _menuItems[_menuFocus].Close != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateClip();
        }

        private void UseSheet(Border card, ClipSheet sheet)
        {
            var brush = sheet.CreateBrush();
            card.BackgroundSizing = BackgroundSizing.OuterBorderEdge; // the brush spans the whole card, so frames line up
            card.Background = brush;
            _menuSheets[card] = (brush, sheet);
        }

        /// <summary>The highlighted card plays its clip; the others show its first frame.</summary>
        private void UpdateClip()
        {
            var focused = _menuFocus >= 0 && _menuFocus < _menuItems.Count ? _menuItems[_menuFocus].El : null;
            _sheetPlayer ??= new SheetPlayer(DispatcherQueue);
            if (focused != null && _menuSheets.TryGetValue(focused, out var c)) _sheetPlayer.Play(focused, c.Brush, c.Sheet);
            else _sheetPlayer.Stop();
        }

        private void StopClip() => _sheetPlayer?.Stop();

        private void SetMenuTab(int tab)
        {
            _menuTab = tab;
            _menuFocus = 0;
            UiSound.Play(ElementSoundKind.MoveNext);
            FillMenuBody();
        }

        // ── State ───────────────────────────────────────────────────────

        private void RefreshMenuState()
        {
            if (!_menuOpen) return;
            var started = DateTime.UtcNow;
            var visuals = _menuVisuals;
            var displayWindow = _menuHwnd;
            _ = Task.Run(() =>
            {
                JsonObject st;
                try { st = CommandCenterBridge.Snapshot(displayWindow); }
                catch (Exception ex) { DebugLogger.Log("[GameMenu] state failed: " + ex.Message); return; }
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_menuOpen || _menuVisuals != visuals) return;
                    if (started < _menuLocalAt.AddMilliseconds(300)) return; // older than a change just made here
                    _menuState = st;
                    ApplyMenuState();
                });
            });
        }

        private void ApplyMenuState()
        {
            var st = _menuState;
            if (st == null) return;
            var m = st["m"] as JsonObject;
            var parts = new List<string>();
            if (Num(m, "bat") is double bat)
                parts.Add($"{bat:0}%" + (Bool(m, "charging") == true ? " ⚡" : ""));
            parts.Add(DateTime.Now.ToString(SettingsStore.Data.Clock24h ? "HH:mm" : "h:mm tt"));
            if (_menuStatus != null) _menuStatus.Text = string.Join("     ", parts);
            foreach (var i in _menuItems) i.Update?.Invoke(st);
        }

        private static double? Num(JsonObject? o, string key)
        {
            if (o?[key] is not JsonValue v) return null;
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<long>(out var l)) return l;
            return null;
        }

        /// <summary>Change the menu's copy of the state right away, so repeated presses build on each other.</summary>
        private void Local(Action<JsonObject> change)
        {
            if (_menuState == null) return;
            _menuLocalAt = DateTime.UtcNow;
            try { change(_menuState); } catch { }
            ApplyMenuState();
        }

        private static JsonObject Sub(JsonObject st, string key) => st[key] as JsonObject ?? (JsonObject)(st[key] = new JsonObject());
        private static bool? Bool(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        private static string? Str(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        private static JsonObject? Obj(JsonObject? o, string key) => o?[key] as JsonObject;

        private async void ChangeMenuDisplay(int w, int h, int hz)
        {
            if (!DeviceProfile.IsLivingRoom)
            {
                if (CommandCenterBridge.Run(new JsonObject { ["t"] = "display", ["w"] = w, ["h"] = h, ["hz"] = hz }) is { } failed)
                    ShowToast(failed);
                RefreshMenuState();
                return;
            }
            if (CommandCenterBridge.PreviewDisplayMode(_menuHwnd, w, h, hz, out var finish) is { } error)
            {
                ShowToast(error);
                return;
            }

            void Finish(bool keep)
            {
                if (finish?.Invoke(keep) is { } failure) ShowToast(failure);
                finish = null;
                if (_menuOpen) ResizeMenuAfterDisplayChange();
                RefreshMenuState();
            }

            ResizeMenuAfterDisplayChange();
            OpenPicker(L10n.Get("ConfirmDisplayMode"), new()
            {
                (L10n.Get("RevertDisplayMode"), false, () => Finish(false)),
                (L10n.Get("KeepDisplayMode"), false, () => Finish(true)),
            }, () => Finish(false));
            await Task.Delay(TimeSpan.FromSeconds(15));
            if (finish != null) ClosePicker();
        }

        private void ResizeMenuAfterDisplayChange()
        {
            if (_menuInShell || _menuWindow == null || !MenuOwnsFocus) return;
            try { _menuWindow.ShowOver(_menuHwnd); }
            catch (Exception ex) { DebugLogger.Log($"[GameMenu] could not resize for display mode: {ex.Message}"); }
        }

        private string MenuSource(JsonObject st) => Str(st, "src") ?? "battery";

        private bool MenuProfileOn(JsonObject st)
        {
            var g = Obj(Obj(st, "watts"), "game");
            return g != null && ((Num(g, "battery") ?? -1) >= 0 || (Num(g, "plugged") ?? -1) >= 0);
        }

        private int MenuWatts(JsonObject st)
        {
            var w = Obj(st, "watts");
            var src = MenuSource(st);
            if (MenuProfileOn(st) && Num(Obj(w, "game"), src) is double gw && gw >= 0) return (int)gw;
            return (int)(Num(Obj(w, "default"), src) ?? 0);
        }

        private bool MenuManual(JsonObject st)
        {
            var man = Obj(Obj(st, "watts"), "manual");
            var scope = Obj(st, "game") != null && MenuProfileOn(st) ? "game" : "default";
            return Bool(Obj(man, scope), MenuSource(st)) == true;
        }

        /// <summary>windows / silent / perf / turbo / manual — Manual is kept even when the watts match a preset.</summary>
        private string MenuMode(JsonObject st)
        {
            int w = MenuWatts(st);
            if (w > 0 && MenuManual(st)) return "manual";
            foreach (var m in MenuModes) if (m.Watts == w) return m.Id;
            return "manual";
        }

        private void MenuSetWatts(int watts, bool manual)
        {
            var st = _menuState;
            if (st == null) return;
            bool game = Obj(st, "game") != null && MenuProfileOn(st);
            string scope = game ? "game" : "default", src = MenuSource(st);
            if (MenuAdaptiveTarget(st) == null && MenuWatts(st) == watts && (MenuMode(st) == "manual") == (manual && watts > 0)) return; // nothing changes (held at an end)
            Local(s2 =>
            {
                var w = Sub(s2, "watts");
                Sub(w, scope)[src] = watts;
                Sub(Sub(w, "manual"), scope)[src] = manual && watts > 0;
                if (game) Obj(w, "adaptive")?.Remove(src);
            });
            CommandCenterBridge.Run(new JsonObject { ["t"] = "watts", ["scope"] = scope, ["src"] = src, ["w"] = watts, ["manual"] = manual });
        }

        // ── Power mode on LT / RT ───────────────────────────────────────

        private static readonly string[] QuickModes = { "silent", "perf", "turbo", "manual" };

        private double? MenuAdaptiveTarget(JsonObject st) =>
            MenuProfileOn(st) ? Num(Obj(Obj(st, "watts"), "adaptive"), MenuSource(st)) : null;

        private string MenuModeLabel(JsonObject st)
        {
            if (Bool(st, "scarlett") == false) return PowerService.OemSoftware;
            if (MenuAdaptiveTarget(st) is double fps) return $"Auto TDP · {fps:0} FPS target";
            int w = MenuWatts(st);
            string mode = MenuMode(st);
            string name = mode == "manual" ? "Manual" : MenuModes.First(x => x.Id == mode).Label;
            return w > 0 ? $"{name}  ·  {w} W" : name;
        }

        /// <summary>LT / RT: Silent → Performance → Turbo → Manual, applied right away and saved like the Performance tab does.</summary>
        private void StepPowerMode(int dir)
        {
            var st = _menuState;
            if (st == null) return;
            if (Bool(st, "scarlett") == false)
            {
                ShowToast(PowerService.Oem(L10n.Get("ArmouryCrateControlSwitchScarlettPerformance2")), ms: 3500);
                return;
            }
            string cur = MenuMode(st);
            int i = MenuAdaptiveTarget(st) == null ? Array.IndexOf(QuickModes, cur) : -1;
            int next = i < 0 ? (dir > 0 ? 0 : QuickModes.Length - 1) : Math.Clamp(i + dir, 0, QuickModes.Length - 1);
            if (next == i) return;
            string id = QuickModes[next];
            if (id == "manual") { int w = MenuWatts(st); MenuSetWatts(w > 0 ? w : 15, true); }
            else MenuSetWatts(MenuModes.First(x => x.Id == id).Watts, false);
            UiSound.Play(ElementSoundKind.Focus);
        }

        private void ShowPowerHud()
        {
            var st = _menuState;
            if (st == null) return;
            bool game = Obj(st, "game") != null && MenuProfileOn(st);
            string where = (game ? "saved for " + (_menuGame?.Name ?? "this game") : "default") + (MenuSource(st) == "plugged" ? ", plugged in" : ", on battery");
            if (_menuHud == null)
            {
                _menuHud = new Border
                {
                    CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 10, 18, 10), Background = Brush(0xEB, 0x11, 0x14, 0x12),
                    BorderBrush = Brush(0x1A, 0xFF, 0xFF, 0xFF), BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 84, 0, 0),
                    OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) },
                };
            }
            _menuHud.Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 14,
                Children =
                {
                    new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Brush(0xFF, 0x84, 0xE0, 0x8C), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = MenuModeLabel(st), FontSize = 16, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = where, FontSize = 13.5, Foreground = Brush(0xFF, 0xA3, 0xAB, 0xA6), VerticalAlignment = VerticalAlignment.Center },
                },
            };
            if (!GameMenuOverlay.Children.Contains(_menuHud)) GameMenuOverlay.Children.Add(_menuHud);
            _menuHud.Opacity = 1;
            _menuHudTimer ??= DispatcherQueue.CreateTimer();
            _menuHudTimer.Stop();
            _menuHudTimer.Interval = TimeSpan.FromMilliseconds(1600);
            _menuHudTimer.IsRepeating = false;
            _menuHudTimer.Tick += HideHud;
            _menuHudTimer.Start();
            void HideHud(DispatcherQueueTimer t, object? _) { t.Tick -= HideHud; if (_menuHud != null) _menuHud.Opacity = 0; }
        }

        private static Border SmallGlyph(string key) => new()
        {
            MinWidth = 28, Height = 20, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1.5), Padding = new Thickness(5, 0, 5, 0),
            BorderBrush = Brush(0xE6, 0xFF, 0xFF, 0xFF), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = key, FontSize = 10, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight },
        };

        // ── Building ────────────────────────────────────────────────────

        private static SolidColorBrush Brush(byte a, byte r, byte g, byte b)
        {
            var color = Color.FromArgb(a, r, g, b);
            if (a >= 180 && r < 40 && g < 40 && b < 40 && (r != 0 || g != 0 || b != 0))
                return Appearance.FromColor(ThemeRole.Panel, color);
            if (a == 255 && r >= 143 && g >= 143 && b >= 143 && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 22)
                return Appearance.FromColor(ThemeRole.Text, color);
            if (a == 255 && r == 0x84 && g == 0xE0 && b == 0x8C)
                return Appearance.FromColor(ThemeRole.Accent, color);
            return new SolidColorBrush(color);
        }

        /// <summary>LB / RB beside the tabs: an outlined rounded box, as on Home.</summary>
        private static Border TabGlyph(string key) => new()
        {
            MinWidth = 32, Height = 24, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1.5), Padding = new Thickness(6, 0, 6, 0),
            BorderBrush = Brush(0xE6, 0xFF, 0xFF, 0xFF), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = key, FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight },
        };

        /// <summary>Hint glyphs in the footer: round for one letter, rounded box for longer labels, as on Home.</summary>
        private static Border HintGlyph(string key) => new()
        {
            MinWidth = 26, Height = 26, CornerRadius = new CornerRadius(key.Length == 1 ? 13 : 7), BorderThickness = new Thickness(1.5), Padding = new Thickness(6, 0, 6, 0),
            BorderBrush = Brush(0xE6, 0xFF, 0xFF, 0xFF),
            Child = new TextBlock { Text = key, FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight },
        };

        private static Border KeyGlyph(string key, Brush? fg = null) => new()
        {
            MinWidth = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1.5), Padding = new Thickness(5, 0, 5, 0),
            BorderBrush = fg ?? Brush(0xFF, 0xA3, 0xAB, 0xA6),
            Child = new TextBlock { Text = key, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = fg ?? Brush(0xFF, 0xA3, 0xAB, 0xA6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight },
        };

        private void BuildGameMenu(Border? previewHost = null)
        {
            if (previewHost == null) GameMenuOverlay.Children.Clear();
            _menuKill = null; _killDialog = null;
            StopClip();
            _menuSheets.Clear();
            _menuHud = null;
            _menuTabEls.Clear();

            // The compositor shows the game window beneath this transparent surface.
            var visuals = new Grid { Opacity = 0, OpacityTransition = new ScalarTransition { Duration = MenuFade } };
            _menuVisuals = visuals;
            // A little blur behind the menu for contrast: the game's last frame from just before the menu opened
            // (the game is frozen on it), blurred, fading in over the game with the menu.
            if (previewHost != null)
                visuals.Children.Add(new Image { Source = new BitmapImage(ShellPreview.SampleGameArt), Stretch = Stretch.UniformToFill });
            else if (_menuGame != null && ClipRecorder.LatestBlurred(PowerService.GameProcessIds(_menuGame)) is { } blurred)
            {
                try
                {
                    var bitmap = new WriteableBitmap(ClipRecorder.Width, ClipRecorder.Height);
                    using (var buffer = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(bitmap.PixelBuffer))
                        buffer.Write(blurred, 0, blurred.Length);
                    bitmap.Invalidate();
                    visuals.Children.Add(new Image { Source = bitmap, Stretch = Stretch.UniformToFill, Opacity = MenuBlurAmount });
                }
                catch (Exception ex) { DebugLogger.Log("[GameMenu] blurred background failed: " + ex.Message); }
            }
            visuals.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 0),
                    GradientStops = { new GradientStop { Color = Color.FromArgb(0xE0, 8, 9, 9), Offset = 0 }, new GradientStop { Color = Color.FromArgb(0x99, 8, 9, 9), Offset = 0.55 }, new GradientStop { Color = Color.FromArgb(0x66, 8, 9, 9), Offset = 1 } },
                },
            });
            visuals.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 1), EndPoint = new Windows.Foundation.Point(0, 0),
                    GradientStops = { new GradientStop { Color = Color.FromArgb(0xE6, 8, 9, 9), Offset = 0 }, new GradientStop { Color = Color.FromArgb(0, 8, 9, 9), Offset = 0.55 } },
                },
            });

            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(76) });
            layout.RowDefinitions.Add(new RowDefinition());
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(60) });

            // Top bar, like Home: a status chip, text tabs between LB / RB, then battery and time.
            var top = new Grid { Padding = new Thickness(40, 0, 40, 0) };
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition());
            _menuPauseIcon = new FontIcon { FontSize = 12 };
            _menuPauseLabel = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold };
            RefreshMenuPauseStatus();
            top.Children.Add(new Border
            {
                Height = 30, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 0, 12, 0), Background = Brush(0x73, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
                    Children = { _menuPauseIcon, _menuPauseLabel },
                },
            });

            var activePlugins = previewHost == null ? PluginCatalogue.Active().ToDictionary(p => p.Id) : null;
            _pinnedMenuPlugins = activePlugins == null ? Array.Empty<OverlayPlugin>() : SettingsStore.Data.PinnedOverlayPlugins
                .Distinct().Where(activePlugins.ContainsKey).Select(id => activePlugins[id]).ToArray();
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < MenuTabCount; i++)
            {
                string title = i < MenuTabs.Length ? MenuTabs[i] : _pinnedMenuPlugins[i - MenuTabs.Length].Name;
                var label = new TextBlock { Text = title, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis };
                var bar = new Border { Width = 26, Height = 3, CornerRadius = new CornerRadius(2),
                    Background = Appearance.Brush(ThemeRole.Focus, 0xFFFFFFFF), HorizontalAlignment = HorizontalAlignment.Center };
                var t = new Border { Background = Brush(0, 0, 0, 0), Child = new StackPanel { Spacing = 4, Children = { label, bar } }, Padding = new Thickness(0, 7, 0, 0) };
                int idx = i;
                if (previewHost == null) t.Tapped += (_, _) => SetMenuTab(idx);
                _menuTabEls.Add(t);
                tabs.Children.Add(t);
            }
            var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
            tabStrip.Children.Add(TabGlyph("LB"));
            tabStrip.Children.Add(new ScrollViewer { Content = tabs, MaxWidth = 680,
                HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
            tabStrip.Children.Add(TabGlyph("RB"));
            Grid.SetColumn(tabStrip, 1);
            top.Children.Add(tabStrip);

            _menuStatus = new TextBlock { FontSize = 15, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_menuStatus, 2);
            top.Children.Add(_menuStatus);
            layout.Children.Add(top);

            _menuBody = new Grid();
            Grid.SetRow(_menuBody, 1);
            layout.Children.Add(_menuBody);

            // Footer: button hints bottom right, like Home
            var hints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 40, 0) };
            var prompts = new List<(string, string)> { ("A", L10n.Get("Select")) };
            if (PowerService.Supported) prompts.Add(("LT / RT", "Power mode"));
            prompts.Add(("Y", L10n.Get("CloseSuspendedGame")));
            prompts.Add(("B", L10n.Get("Resume")));
            foreach (var (k, l) in prompts)
            {
                var hint = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { HintGlyph(k), new TextBlock { Text = l, FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center } } };
                if (k == "Y") _menuCloseHint = hint;
                hints.Children.Add(hint);
            }
            Grid.SetRow(hints, 2);
            layout.Children.Add(hints);

            visuals.Children.Add(layout);
            if (previewHost == null) GameMenuOverlay.Children.Add(visuals);
            else
            {
                visuals.Width = 1140;
                visuals.Height = 640;
                previewHost.Child = new Viewbox { Child = visuals, StretchDirection = StretchDirection.DownOnly };
                visuals.Opacity = 1;
            }
            FillMenuBody();
        }

        private void FillMenuBody()
        {
            if (_menuBody == null) return;
            for (int i = 0; i < _menuTabEls.Count; i++)
            {
                bool on = i == _menuTab;
                var parts = (StackPanel)_menuTabEls[i].Child;
                var label = (TextBlock)parts.Children[0];
                label.FontWeight = on ? FontWeights.Bold : FontWeights.Normal;
                label.Foreground = on ? Brush(0xFF, 0xFF, 0xFF, 0xFF) : Brush(0xFF, 0xB8, 0xBF, 0xBB);
                parts.Children[1].Opacity = on ? 1 : 0;
                if (on && _pinnedMenuPlugins.Length > 0) _menuTabEls[i].StartBringIntoView();
            }
            _menuBody.Children.Clear();
            _menuItems.Clear();
            _menuList = null;
            // The performance overlay would sit on the menu's top bar; it stays only where its own settings are.
            OverlayService.HideForMenu(_menuOpen && _menuTab != 1);
            if (_menuTab == 0) BuildMenuGameTab();
            else BuildMenuSettings(_menuTab);
            _menuFocus = Math.Clamp(_menuFocus, 0, Math.Max(0, _menuItems.Count - 1));
            UpdateMenuFocus();
            ApplyMenuState();
        }

        private MenuItem AddItem(Border el, int row, int col, Action? activate = null, Action<int>? adjust = null, Action<JsonObject>? update = null)
        {
            el.BorderThickness = new Thickness(3);
            el.BorderBrush = Brush(0, 0, 0, 0);
            var item = new MenuItem { El = el, Row = row, Col = col };
            _menuItems.Add(item);
            if (_tourMenuShowing) return item;
            item.Activate = activate;
            item.Adjust = adjust;
            item.Update = update;
            el.Tapped += (_, _) =>
            {
                _menuFocus = _menuItems.IndexOf(item);
                UpdateMenuFocus();
                if (item.Activate != null) item.Activate(); else item.Adjust?.Invoke(+1);
            };
            return item;
        }

        private List<Game> RecentMenuGames() => LibraryService.Games
            .Where(game => !game.IsApp && !LibraryService.IsHidden(game) && game.LastPlayed > 0 && game.Key != _menuGame?.Key)
            .OrderByDescending(game => game.LastPlayed).Take(8).ToList();

        private void OpenMenuRecents()
        {
            var games = RecentMenuGames();
            if (games.Count == 0) { ShowToast("No recently played games."); return; }
            OpenPicker("Recently played", games.Select(game => (game.Name, false, (Action)(() =>
            {
                MenuGoHome();
                OpenLaunch(game);
            }))).ToList());
        }

        // Game tab
        private void BuildMenuGameTab()
        {
            if (_menuGame == null)
            {
                var root = new StackPanel { Padding = new Thickness(50, 24, 50, 24), Spacing = 16 };
                root.Children.Add(new TextBlock { Text = "Quick Access", FontSize = 30 });
                var close = new Border { Padding = new Thickness(18), Background = Appearance.Brush(ThemeRole.Card, 0xFF222725),
                    Child = new TextBlock { Text = "Close Quick Access", FontSize = 18 } };
                root.Children.Add(close);
                AddItem(close, 0, 0, () => ResumeFromMenu());
                if (RecentMenuGames().Count > 0)
                {
                    var recent = new Border { Padding = new Thickness(18), Background = Appearance.Brush(ThemeRole.Card, 0xFF222725),
                        Child = new TextBlock { Text = "Recently played", FontSize = 18 } };
                    root.Children.Add(recent);
                    AddItem(recent, 1, 0, OpenMenuRecents);
                }
                _menuBody!.Children.Add(root);
                return;
            }
            var g = _menuGame;
            var others = _tourMenuShowing
                ? new List<SuspendedGame> { new() { Key = "tour:fablewood", Name = "Fablewood", At = DateTime.Now.AddMinutes(-14) } }
                : QuickResume.Games.Where(x => x.Key != g.Key).GroupBy(x => x.Key).Select(x => x.First()).OrderByDescending(x => x.At).ToList();
            bool shelf = others.Count > 0;

            // One column that stacks naturally (nothing gets squeezed or clipped): hero, then Switch to.
            // Hero near the top, Switch to along the bottom, open space between them.
            var page = new Grid { Padding = new Thickness(64, 36, 40, 28) };
            page.RowDefinitions.Add(new RowDefinition());
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Hero, like Home's: source chip, title, status line, then the buttons.
            var hero = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Top };
            hero.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 3, 9, 4), Background = Brush(0x8C, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = g.SourceLabel, FontSize = 12.5, FontWeight = FontWeights.SemiBold },
            });
            hero.Children.Add(new TextBlock { Text = g.Name, FontSize = shelf ? 38 : 44, FontWeight = FontWeights.ExtraBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left });

            var started = GameSession.StartedAt(g);
            string Played() => started is DateTime s0 ? Duration(DateTime.Now - s0) : "";
            var statusLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var statusText = new TextBlock { FontSize = 15.5, Foreground = Brush(0xFF, 0xD4, 0xD9, 0xD6), VerticalAlignment = VerticalAlignment.Center };
            statusLine.Children.Add(statusText);
            // Power mode chip: LT / RT change it from anywhere in this menu.
            var modeText = new TextBlock { FontSize = 15.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            // Power mode between LT / RT glyphs (they change it); a popup confirms each change.
            _menuModeChip = new Border
            {
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
                    Children = { new TextBlock { Text = "·", FontSize = 15.5, Foreground = Brush(0xFF, 0xD4, 0xD9, 0xD6), VerticalAlignment = VerticalAlignment.Center },
                        SmallGlyph("LT"), modeText, SmallGlyph("RT") } },
            };
            if (PowerService.Supported) statusLine.Children.Add(_menuModeChip);
            hero.Children.Add(statusLine);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 6, 0, 0) };
            var defs = new (string Glyph, string Label, Action Act, bool Main)[]
            {
                ("A", "Resume", () => ResumeFromMenu(), true),
                ("\uE80F", "Home", MenuGoHome, false),
                ("\uE769", "Suspend", MenuSuspend, false),
                ("\uE711", "Close game", MenuAskClose, false),
                ("\uE712", "More", () => OpenPicker("More", new List<(string, bool, Action)>
                {
                    ("Screenshot", false, MenuScreenshot), ("Quick Access", false, () => SetMenuTab(3)), ("Recently played", false, OpenMenuRecents),
                }), false),
            };
            foreach (var d in defs)
            {
                var fg = d.Main ? Appearance.ButtonText(0xFF0B1A0C) : Brush(0xFF, 0xFF, 0xFF, 0xFF);
                FrameworkElement icon = d.Glyph.Length == 1 && char.IsLetter(d.Glyph[0])
                    ? new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1.5), BorderBrush = fg,
                        Child = new TextBlock { Text = d.Glyph, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight } }
                    : new FontIcon { Glyph = d.Glyph, FontSize = 15, Foreground = fg };
                var btn = new Border
                {
                    Height = 44, CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 0, 18, 0),
                    Background = d.Main ? Appearance.Brush(ThemeRole.Button, 0xFF84E08C) : Brush(0xB8, 0x3C, 0x42, 0x3F),
                    Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center,
                        Children = { icon, new TextBlock { Text = d.Label, FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = fg, VerticalAlignment = VerticalAlignment.Center } } },
                };
                buttons.Children.Add(btn);
                AddItem(btn, 0, buttons.Children.Count - 1, d.Act);
            }
            hero.Children.Add(buttons);
            page.Children.Add(hero);

            // Bottom: "Switch to" — suspended games (their last frame) and Home
            if (shelf)
            {
                var head = new Grid();
                head.Children.Add(new TextBlock { Text = L10n.Get("SwitchToHeading"), FontSize = 13, FontWeight = FontWeights.Bold, CharacterSpacing = 80, Foreground = Brush(0xFF, 0xA3, 0xAB, 0xA6) });
                long held = _tourMenuShowing ? 3L << 30 : QuickResume.Games.Sum(x => x.CommitBytes);
                head.Children.Add(new TextBlock
                {
                    Text = L10n.Format("Text000GBHeldBySuspendedGames", held / 1073741824.0),
                    FontSize = 13, Foreground = Brush(0xFF, 0xA3, 0xAB, 0xA6), HorizontalAlignment = HorizontalAlignment.Right,
                });
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, Padding = new Thickness(14, 12, 14, 12) };
                int col = 0;
                foreach (var other in others)
                {
                    var game = LibraryService.Games.FirstOrDefault(x => x.Key == other.Key);
                    var key = other.Key;
                    // The clip (first frame frozen, plays when highlighted); without one, the game's art.
                    string? art = game?.LocalLandscape ?? game?.LocalHero ?? game?.LocalCover;
                    var card = SwitchCard(art, other.Name, "Suspended " + Duration(DateTime.Now - other.At) + " ago", null);
                    if (art == null && game != null) _ = FillCardArtAsync(card, game);
                    if (SettingsStore.Data.ClipsInMenu && other.Clip != null)
                    {
                        if (ClipSheet.Ready(other.Clip) is { } sheet) UseSheet(card, sheet);
                        else
                        {
                            var pending = card;
                            _ = ClipSheet.LoadAsync(other.Clip).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                            {
                                if (t.Result is { } loaded && _menuOpen && pending.Parent != null) { UseSheet(pending, loaded); UpdateClip(); }
                            }), TaskScheduler.Default);
                        }
                    }
                    row.Children.Add(card);
                    var item = AddItem(card, 1, col++, () => MenuSwitchTo(key));
                    item.Suspended = other;
                    item.Close = () => { _menuKill = other; ShowKillDialog(); };
                }
                var home = SwitchCard(null, "Home", "Suspends " + g.Name, "");
                row.Children.Add(home);
                AddItem(home, 1, col, () =>
                {
                    var error = SuspendMenuGame(g);
                    if (error != null) { ShowToast("Can't suspend: " + error, ms: 4500); return; }
                    ReturnHomeFromGameMenu();
                });
                var shelfPanel = new StackPanel { Spacing = 10, Children = { head, new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
                Grid.SetRow(shelfPanel, 1);
                page.Children.Add(shelfPanel);
            }

            // Live numbers (not focusable): piggyback on the resume button's update.
            if (_tourMenuShowing)
            {
                statusText.Text = L10n.Get("Paused");
                modeText.Text = L10n.Get("Performance17W");
            }
            else _menuItems[0].Update = st =>
            {
                var parts = new List<string> { MenuGamePaused ? "Paused" : "Running" };
                if (Played() is { Length: > 0 } p) parts.Add("playing for " + p);
                if (FpsService.Current() is { } f) parts.Add(f.Fps + " FPS");
                statusText.Text = string.Join("  ·  ", parts);
                modeText.Text = MenuModeLabel(st);
            };
            _menuBody!.Children.Add(page);
        }

        /// <summary>Games with no artwork of their own on disk (added by hand, Xbox…) get Scarlett's copy, unless a clip is showing.</summary>
        private async Task FillCardArtAsync(Border card, Game game)
        {
            try
            {
                var path = await ArtworkService.GetAsync(game, ArtKind.Landscape) ?? await ArtworkService.GetAsync(game, ArtKind.Hero);
                if (path == null || _menuSheets.ContainsKey(card)) return;
                if (ClipSheet.ArtBrush(path) is { } brush) card.Background = brush;
            }
            catch (Exception ex) { DebugLogger.Log("[GameMenu] card artwork failed: " + ex.Message); }
        }

        /// <summary>A "Switch to" card: the game's last frame (or art), its name and when it was suspended.</summary>
        private Border SwitchCard(string? image, string name, string sub, string? glyph)
        {
            // The picture is the card's background brush, so it follows the rounded corners.
            Brush back = Brush(0xFF, 0x1B, 0x22, 0x1D);
            if (image != null)
            {
                back = ClipSheet.ArtBrush(image) ?? back;
            }
            var inner = new Grid();
            if (glyph != null) inner.Children.Add(new FontIcon { Glyph = glyph, FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 26) });
            inner.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 1), EndPoint = new Windows.Foundation.Point(0, 0),
                    GradientStops = { new GradientStop { Color = Color.FromArgb(0xD9, 0, 0, 0), Offset = 0 }, new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0.7 } },
                },
            });
            inner.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 10), Spacing = 1,
                Children =
                {
                    new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = sub, FontSize = 12, Foreground = Brush(0xC0, 0xFF, 0xFF, 0xFF), TextTrimming = TextTrimming.CharacterEllipsis },
                },
            });
            var card = new Border { Width = 236, Height = 133, CornerRadius = new CornerRadius(12), Background = back, Child = inner, Tag = "grow" };
            card.CenterPoint = new System.Numerics.Vector3(118, 66.5f, 0);
            card.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };
            return card;
        }

        private static string Duration(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00}" : $"{Math.Max(1, t.Minutes)} min";

        private static Border Card(string title, UIElement content) => new()
        {
            Background = Brush(0x17, 0xFF, 0xFF, 0xFF), CornerRadius = new CornerRadius(16), Padding = new Thickness(20, 16, 20, 18),
            Child = new StackPanel
            {
                Spacing = 12,
                Children = { new TextBlock { Text = title.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeights.Bold, CharacterSpacing = 80, Foreground = Brush(0xFF, 0x8F, 0x98, 0x92) }, content },
            },
        };

        /// <summary>The settings list is as wide as the screen allows, up to 1040: a large Interface size leaves less room than that.</summary>
        private double MenuListWidth => GameMenuOverlay.ActualWidth > 0 ? Math.Clamp(GameMenuOverlay.ActualWidth - 80, 320, 1040) : 1040;

        private void FitMenuList()
        {
            if (_menuList != null) _menuList.Width = MenuListWidth;
        }

        // Settings tabs: one centred list (like Xbox settings) with section headings. Up / Down move,
        // Left / Right change the value, A changes it too or runs the action.
        private void BuildMenuSettings(int tab)
        {
            var cols = new StackPanel { Spacing = 6, Width = MenuListWidth, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 20, 0, 40) };
            _menuList = cols;
            int row = 0;
            void AddCard(string title, Action<StackPanel> fill)
            {
                var body = new StackPanel { Spacing = 6 };
                fill(body);
                if (body.Children.Count == 0) return;
                cols.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 13, FontWeight = FontWeights.Bold, CharacterSpacing = 80,
                    Foreground = Brush(0xFF, 0x8F, 0x98, 0x92), Margin = new Thickness(6, cols.Children.Count == 0 ? 0 : 22, 0, 4) });
                cols.Children.Add(body);
            }
            // A row: label (+ detail) on the left; on the right the value with ‹ › (Left / Right change it),
            // a slider bar (fraction), or a ▾ for a dropdown / A for an action.
            Border Row(StackPanel host, string label, Func<JsonObject, string> value, Action? activate, Action<int>? adjust,
                       string? detail = null, Func<JsonObject, bool>? enabled = null, Func<JsonObject, double?>? fraction = null, bool dropdown = false)
            {
                var g = new Grid { ColumnSpacing = 16 };
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = label, FontSize = 16, FontWeight = FontWeights.SemiBold });
                if (detail != null) text.Children.Add(new TextBlock { Text = detail, FontSize = 13, Foreground = Brush(0xFF, 0xA3, 0xAB, 0xA6), TextWrapping = TextWrapping.WrapWholeWords });
                g.Children.Add(text);
                var val = new TextBlock { FontSize = 16, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
                var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
                Border? fill = null, knob = null;
                FrameworkElement? slider = null;
                if (fraction != null)
                {
                    var track = new Grid { Width = 260, Height = 16, VerticalAlignment = VerticalAlignment.Center };
                    track.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Brush(0x33, 0xFF, 0xFF, 0xFF) });
                    fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Brush(0xFF, 0xFF, 0xFF, 0xFF), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                    track.Children.Add(fill);
                    knob = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Brush(0xFF, 0xFF, 0xFF, 0xFF), HorizontalAlignment = HorizontalAlignment.Left };
                    track.Children.Add(knob);
                    slider = track;
                    right.Children.Add(new TextBlock { Text = "−", FontSize = 18, Foreground = Brush(0xFF, 0x8F, 0x98, 0x92), VerticalAlignment = VerticalAlignment.Center });
                    right.Children.Add(track);
                    right.Children.Add(new TextBlock { Text = "+", FontSize = 18, Foreground = Brush(0xFF, 0x8F, 0x98, 0x92), VerticalAlignment = VerticalAlignment.Center });
                    val.MinWidth = 64;
                    right.Children.Add(val);
                }
                else if (dropdown)
                {
                    right.Children.Add(val);
                    right.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 14, Foreground = Brush(0xFF, 0x8F, 0x98, 0x92) });
                }
                else if (adjust != null)
                {
                    right.Children.Add(new TextBlock { Text = "‹", FontSize = 20, Foreground = Brush(0xFF, 0x8F, 0x98, 0x92), VerticalAlignment = VerticalAlignment.Center });
                    val.MinWidth = 150;
                    val.TextAlignment = TextAlignment.Center;
                    right.Children.Add(val);
                    right.Children.Add(new TextBlock { Text = "›", FontSize = 20, Foreground = Brush(0xFF, 0x8F, 0x98, 0x92), VerticalAlignment = VerticalAlignment.Center });
                }
                else
                {
                    right.Children.Add(val);
                    if (activate != null) right.Children.Add(KeyGlyph("A"));
                }
                Grid.SetColumn(right, 1);
                g.Children.Add(right);
                var el = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(20, 14, 20, 14), Background = Brush(0x14, 0xFF, 0xFF, 0xFF), Child = g };
                host.Children.Add(el);
                // Show the change straight away (not when Command Center next reports), and knock against the end when
                // the value can't go further.
                Action<int>? step = adjust == null ? null : dir =>
                {
                    var st0 = St();
                    string? before = st0 != null ? value(st0) : null;
                    double? fBefore = st0 != null ? fraction?.Invoke(st0) : null;
                    adjust(dir);
                    ApplyMenuState();
                    var st1 = St();
                    if (st1 == null) return;
                    double? fAfter = fraction?.Invoke(st1);
                    bool stuck = fraction != null
                        ? fAfter is double fa && fBefore is double fb && Math.Abs(fa - fb) < 0.0001 && (dir < 0 ? fa <= 0.001 : fa >= 0.999)
                        : before == value(st1);
                    if (stuck) SliderMotion.Bump(slider ?? (UIElement)val, dir);
                };
                AddItem(el, row++, 0, activate, step, st =>
                {
                    val.Text = value(st);
                    bool on = enabled?.Invoke(st) ?? true;
                    el.Opacity = on ? 1 : 0.45;
                    if (fill != null)
                        SliderMotion.To(fill, 260 * Math.Clamp(fraction!(st) ?? 0, 0, 1), w =>
                        {
                            fill.Width = w;
                            knob!.Margin = new Thickness(Math.Clamp(w - 8, 0, 244), 0, 0, 0);
                        });
                });
                return el;
            }
            static T Step<T>(IList<T> list, T cur, int dir)
            {
                int i = list.IndexOf(cur);
                if (i < 0) return list[0];
                return list[Math.Clamp(i + dir, 0, list.Count - 1)]; // stops at the ends instead of wrapping
            }
            JsonObject? St() => _menuState;

            if (tab == 1)
            {
                if (PowerService.Supported)
                    AddCard("Power · " + (PowerService.Source == PowerSource.Plugged ? "plugged in" : "on battery"), body =>
                {
                    var st0 = St();
                    bool hasGame = st0 == null || Obj(st0, "game") != null;
                    bool scarlett = st0 == null || Bool(st0, "scarlett") == true;
                    if (!scarlett)
                    {
                        body.Children.Add(new TextBlock { Text = PowerService.Oem(L10n.Get("ArmouryCrateControlSwitchScarlettPerformance")), FontSize = 14, Foreground = Brush(0xFF, 0xA3, 0xAB, 0xA6), TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(6, 0, 0, 0) });
                        return;
                    }
                    if (hasGame)
                        Row(body, "Game profile", st => MenuProfileOn(st) ? "On" : "Off", null, _ =>
                        {
                            var st = St(); if (st == null) return;
                            bool on = !MenuProfileOn(st);
                            var d = Obj(Obj(st, "watts"), "default");
                            var dm = Obj(Obj(Obj(st, "watts"), "manual"), "default");
                            foreach (var src in new[] { "battery", "plugged" })
                                CommandCenterBridge.Run(new JsonObject { ["t"] = "watts", ["scope"] = "game", ["src"] = src, ["w"] = on ? (int)(Num(d, src) ?? 0) : -1, ["manual"] = on && Bool(dm, src) == true });
                            RefreshMenuState();
                        }, "On: " + _menuGame?.Name + " keeps its own settings. Off: it uses your defaults.");
                    Row(body, "Operating mode", st =>
                    {
                        int w = MenuWatts(st);
                        return MenuMode(st) switch { "manual" => "Manual", "windows" => "Windows", var id => MenuModes.First(x => x.Id == id).Label } + (w > 0 ? $" · {w} W" : "");
                    }, null, dir =>
                    {
                        var st = St(); if (st == null) return;
                        var next = Step(MenuModes.Select(x => x.Id).ToList(), MenuMode(st), dir);
                        int w = MenuWatts(st);
                        if (next == "manual") MenuSetWatts(w > 0 ? w : 15, true);
                        else MenuSetWatts(MenuModes.First(x => x.Id == next).Watts, false);
                    }, "Windows · Silent 13 W · Performance 17 W · Turbo 25 W · Manual");
                    Row(body, "Manual power limit", st => MenuMode(st) == "manual" ? MenuWatts(st) + " W" : "—", null,
                        dir => { var st = St(); if (st == null) return; int w = MenuWatts(st); MenuSetWatts(Math.Clamp((w > 0 ? w : 15) + dir, 7, 35), true); },
                        "7–35 W (changing it switches to Manual)", st => MenuMode(st) == "manual",
                        fraction: st => MenuMode(st) == "manual" ? (MenuWatts(st) - 7) / 28.0 : 0);
                });
                AddCard("Performance overlay", body =>
                {
                    string Ov(JsonObject st, string k) => Str(Obj(st, "ov"), k) ?? "";
                    void SetOv(string k, string v) { Local(st => Sub(st, "ov")[k] = v); CommandCenterBridge.Run(new JsonObject { ["t"] = "overlay", [k] = v }); }
                    Row(body, "Style", st => MenuOverlayStyles.FirstOrDefault(x => x.Id == Ov(st, "style")).Label ?? "Off", null,
                        dir => { var st = St(); if (st == null) return; SetOv("style", Step(MenuOverlayStyles.Select(x => x.Id).ToList(), Ov(st, "style") is { Length: > 0 } v ? v : "off", dir)); },
                        "Off · Minimal · Row · Compact · Full");
                    Row(body, "Position", st => MenuOverlayPos.FirstOrDefault(x => x.Id == Ov(st, "pos")).Label ?? "Top right", null, null,
                        enabled: st => Ov(st, "style") is not ("" or "off"), dropdown: true);
                    _menuItems[^1].Activate = () =>
                    {
                        var st = St(); if (st == null) return;
                        OpenPicker("Overlay position", MenuOverlayPos.Select(x => (x.Label, Ov(st, "pos") == x.Id, (Action)(() => SetOv("pos", x.Id)))).ToList());
                    };
                    Row(body, "Size", st => Ov(st, "size") switch { "S" => "Small", "L" => "Large", _ => "Medium" }, null,
                        dir => { var st = St(); if (st == null) return; SetOv("size", Step(new List<string> { "S", "M", "L" }, Ov(st, "size") is { Length: > 0 } sz ? sz : "M", dir)); },
                        enabled: st => Ov(st, "style") is not ("" or "off"));
                    if (FpsService.Status != "ok")
                        body.Children.Add(new TextBlock { FontSize = 13, Foreground = Brush(0xFF, 0xF5, 0x9E, 0x0B), TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(6, 4, 0, 0),
                            Text = FpsService.Status == "signin" ? "Frame counter set up: sign out and back in to turn it on." : "The frame counter needs a one-time setup: Command Center widget → Performance overlay." });
                });
            }
            else if (tab == 2)
            {
                AddCard("Screen", body =>
                {
                    List<string> Modes(JsonObject st) => (Obj(st, "disp")?["modes"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new();
                    List<int> Rates(JsonObject st) => (Obj(st, "disp")?["rates"] as JsonArray)?.Select(x => x?.GetValue<int>() ?? 0).Where(x => x > 0).ToList() ?? new();
                    string Cur(JsonObject st) => $"{Num(Obj(st, "disp"), "w"):0}x{Num(Obj(st, "disp"), "h"):0}";
                    Row(body, "Resolution", st => Num(Obj(st, "disp"), "w") is double w ? $"{w:0} × {Num(Obj(st, "disp"), "h"):0}" : "—", () =>
                    {
                        var st = St(); if (st == null) return;
                        var modes = Modes(st);
                        OpenPicker("Resolution", modes.Select((m, i) => (m.Replace("x", " × ") + (i == 0 && !DeviceProfile.IsLivingRoom ? "  (native)" : ""), m == Cur(st), (Action)(() =>
                        {
                            var p = m.Split('x');
                            ChangeMenuDisplay(int.Parse(p[0]), int.Parse(p[1]), (int)(Num(Obj(st, "disp"), "hz") ?? 0));
                        }))).ToList());
                    }, null, "Lower resolutions run faster and use less power", dropdown: true);
                    Row(body, "Refresh rate", st => Num(Obj(st, "disp"), "hz") is double hz ? $"{hz:0} Hz" : "—", () =>
                    {
                        var st = St(); if (st == null) return;
                        int cur = (int)(Num(Obj(st, "disp"), "hz") ?? 0);
                        OpenPicker("Refresh rate", Rates(st).Select(r => ($"{r} Hz", r == cur, (Action)(() =>
                        {
                            ChangeMenuDisplay(0, 0, r);
                        }))).ToList());
                    }, null, dropdown: true);
                    Row(body, "Frame-rate limit", _ => FrameRateLimitText(), () =>
                    {
                        var state = AmdGraphics.ReadFrameLimit();
                        var options = SupportedFrameRatePresets(state);
                        if (options.Length == 0) { ShowToast("Frame-rate control is not available on this graphics driver."); return; }
                        OpenPicker("Frame-rate limit", options.Select(fps =>
                            (FrameRatePresetLabel(fps), fps == CurrentFrameRatePreset(state),
                                (Action)(() => { SetFrameRatePreset(fps); ApplyMenuState(); }))).ToList());
                    }, StepFrameRatePreset, "Unlimited, 30, 40, 60, 90 or 120 FPS", enabled: _ => AmdGraphics.ReadFrameLimit().Supported, dropdown: true);
                    if (!DeviceProfile.IsLivingRoom)
                        Row(body, "Brightness", st => Num(Obj(st, "disp"), "bright") is double b ? $"{b:0}%" : "—", null, dir =>
                    {
                        var st = St(); if (st == null) return;
                        int b = Math.Clamp((int)(Num(Obj(st, "disp"), "bright") ?? 50) + dir * 5, 0, 100);
                        Local(s2 => Sub(s2, "disp")["bright"] = b);
                        CommandCenterBridge.Run(new JsonObject { ["t"] = "brightness", ["v"] = b });
                    }, enabled: st => Num(Obj(st, "disp"), "bright") != null, fraction: st => Num(Obj(st, "disp"), "bright") / 100);
                });
            }
            else if (tab == 5 || tab >= MenuTabs.Length)
            {
                var plugins = tab == 5 ? PluginCatalogue.Active().ToArray() : new[] { _pinnedMenuPlugins[tab - MenuTabs.Length] };
                AddCard(tab == 5 ? "Plugins" : plugins[0].Name, body =>
                {
                    if (plugins.Length == 0)
                        Row(body, "No enabled plugins", _ => "", null, null, "Install and enable plugins from Scarlett Settings.");
                    foreach (var plugin in plugins)
                    {
                        bool lossless = plugin.Permission == "lossless-scaling.open";
                        Row(body, lossless ? "Open Lossless Scaling settings" : plugin.Name,
                            state => plugin.Permission == "battery.read" && Num(Obj(state, "m"), "bat") is double percent
                                ? $"{percent:0}%" : "", lossless ? OpenLosslessScaling : null, null, plugin.Description);
                    }
                });
            }
            else if (tab == 4)
            {
                AddCard("Controller mapping", body =>
                {
                    if (_menuGame is { } game)
                        Row(body, "This game", _ => SettingsStore.Data.GameControllerMaps.ContainsKey(game.Key) ? "Custom" : "Default",
                            () => OpenControllerMap(game), null);
                    Row(body, "Default game map", _ => "", () => OpenControllerMap(null), null,
                        "Assign keyboard keys to controller buttons.");
                });
                if (TriggersAdjustable)
                    AddCard("Triggers" + (_menuGame is { } tg ? " · " + tg.Name : ""), body =>
                    {
                        var tgame = _menuGame;
                        body.Children.Add(new TriggerMeter(null, () => TriggerPoints(tgame), height: 130, hint: false) { Margin = new Thickness(0, 4, 0, 4) });
                        // With the game in front, Windows only shares one combined trigger reading with Scarlett.
                        body.Children.Add(new TextBlock
                        {
                            Text = L10n.Get("OverGameScarlettSeesOneTrigger"),
                            FontSize = 13, TextWrapping = TextWrapping.WrapWholeWords, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Center,
                            TextAlignment = TextAlignment.Center, Foreground = Brush(0xFF, 0x8F, 0x98, 0x92), Margin = new Thickness(0, 0, 0, 8),
                        });
                        foreach (var left in new[] { true, false })
                            Row(body, left ? "Left trigger actuation" : "Right trigger actuation", _ => TriggerValue(tgame, left), null,
                                dir => AdjustTrigger(tgame, left, dir),
                                left ? "How far you pull before it counts as fully pressed. Pull the triggers to see where the line falls; it applies when you go back to the game." : null,
                                fraction: _ => (left ? TriggerPoints(tgame).Left : TriggerPoints(tgame).Right) / 100.0);
                        if (tgame != null)
                            Row(body, "Use the default triggers", _ => GameControllerMapping.TriggersOf(tgame, inherit: false) == null ? "In use" : "",
                                () => { SettingsStore.Data.GameTriggers.Remove(tgame.Key); SettingsStore.Save(); }, null);
                    });
            }
            else
            {
                if (DeviceProfile.IsLivingRoom)
                    AddCard("Quick Settings", body => Row(body, "Audio, display and connections",
                        _ => "", () => { MenuGoHome(); OpenLivingRoomQuickSettings(); }, null));
                AddCard("Connections and battery", body =>
                {
                    Row(body, "Battery", st => Num(Obj(st, "m"), "bat") is double percent
                        ? $"{percent:0}%" + (Num(Obj(st, "m"), "leftMin") is double min ? $" · {min:0} min" : "") : "—", null, null);
                    Row(body, "Wi-Fi settings", _ => "", () => { ResumeFromMenu(); _ = OpenUriAsync("ms-settings:network-wifi"); }, null);
                    Row(body, "Bluetooth settings", _ => "", () => { ResumeFromMenu(); _ = OpenUriAsync("ms-settings:bluetooth"); }, null);
                });
                AddCard("Sound", body =>
                {
                    Row(body, "Volume", st => Num(Obj(st, "sys"), "vol") is double v ? $"{v:0}" : "—", null, dir =>
                    {
                        var st = St(); if (st == null) return;
                        int v = Math.Clamp((int)(Num(Obj(st, "sys"), "vol") ?? 50) + dir * 5, 0, 100);
                        Local(s2 => Sub(s2, "sys")["vol"] = v);
                        CommandCenterBridge.Run(new JsonObject { ["t"] = "volume", ["v"] = v });
                    }, fraction: st => Num(Obj(st, "sys"), "vol") / 100);
                    Row(body, "Mute", st => Bool(Obj(st, "sys"), "mute") == true ? "On" : "Off", null, _ =>
                    {
                        bool on = !(Bool(Obj(St(), "sys"), "mute") ?? false);
                        Local(s2 => Sub(s2, "sys")["mute"] = on);
                        CommandCenterBridge.Run(new JsonObject { ["t"] = "mute", ["on"] = on });
                    });
                });
                if (PowerService.Supported)
                    AddCard("Battery", body =>
                {
                    Row(body, "Charge limit", st => $"{Num(Obj(st, "sys"), "charge") ?? 100:0}%", null, dir =>
                    {
                        var st = St(); if (st == null) return;
                        int next = Step(new List<int> { 60, 80, 100 }, (int)(Num(Obj(st, "sys"), "charge") ?? 100), dir);
                        Local(s2 => Sub(s2, "sys")["charge"] = next);
                        CommandCenterBridge.Run(new JsonObject { ["t"] = "charge", ["v"] = next });
                    }, "60% · 80% · 100% — lower is kinder to the battery when you play plugged in");
                });
                AddCard("Power", body =>
                {
                    Row(body, "Sleep", _ => "", () =>
                    {
                        var (game, paused) = CloseMenuForSleep();
                        if (Services.Sleep.SleepEngineMode.Upstream) PowerActions.Sleep();
                        else EnhancedSleepService.RequestSleep(game, paused);
                    }, null, SettingsStore.Data.EnhancedSleep ? L10n.Get("EnhancedSleepDescription") : null);
                    Row(body, "Restart", _ => "", () => { MenuGoHome(); Confirm(PanelSide.Full, "Restart Windows?", "Restart", PowerActions.Restart); }, null);
                    Row(body, "Shut down", _ => "", () => { MenuGoHome(); Confirm(PanelSide.Full, "Shut down Windows?", "Shut down", PowerActions.ShutDown); }, null);
                    Row(body, "Task Manager", _ => "", () => { HideGameMenu(); CommandCenterBridge.Run(new JsonObject { ["t"] = "action", ["name"] = "taskmgr" }); }, null);
                });
            }
            _menuBody!.Children.Add(new ScrollViewer { Content = cols, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
        }
    }
}
