using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using WinRT.Interop;

namespace Scarlett
{
    /// <summary>
    /// Scarlett's one window: full screen, borderless. Shows the launcher (ShellPage), or the setup screen
    /// (SetupPage) when Xbox mode isn't ready for Scarlett yet.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        private const int DwmCornerPreference = 33, DwmSquareCorners = 1;
        private const int DwmTransitionsForceDisabled = 3;

        private readonly IntPtr _hwnd;
        private readonly GameControllerMapping _controllerMapping;
        private readonly DispatcherQueueTimer _menuShortcut;
        private readonly LivingRoomHotkeys _keyboardShortcuts;
        private readonly ControllerMenuShortcut _menuPress = new();
        private readonly ControllerTapShortcut _xboxTap = new();
        private bool _shuttingDown;
        private bool _menuOpening;
        private bool _leaving;
        private ulong? _displayApplied;

        public MainWindow()
        {
            DebugLogger.Log("[Startup] loading main window XAML");
            InitializeComponent();
            DebugLogger.Log("[Startup] main window XAML loaded");

            if (AppWindow.Presenter is OverlappedPresenter overlapped)
            {
                overlapped.SetBorderAndTitleBar(false, false);
                overlapped.IsResizable = false;
                overlapped.IsMinimizable = false;
            }
            AppWindow.SetIcon(System.IO.Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Assets", "AppIcon.ico"));

            _hwnd = WindowNative.GetWindowHandle(this);
            _keyboardShortcuts = new LivingRoomHotkeys(_hwnd,
                () => DispatcherQueue.TryEnqueue(() => HandleMenuRequest(allowHomeOverlay: false, keyboard: true)),
                () => DispatcherQueue.TryEnqueue(ReturnLivingRoomHome));
            App.MainHwnd = _hwnd;
            int square = DwmSquareCorners;
            DwmSetWindowAttribute(_hwnd, DwmCornerPreference, ref square, sizeof(int));
            // No open / restore animation: Scarlett appears in place (the in-game menu does its own fade).
            int noTransitions = 1;
            DwmSetWindowAttribute(_hwnd, DwmTransitionsForceDisabled, ref noTransitions, sizeof(int));

            ForegroundMonitor.Start(DispatcherQueue);
            ForegroundMonitor.Changed += UpdateLauncherForeground;
            Activated += (_, _) => UpdateLauncherForeground();
            _menuShortcut = DispatcherQueue.CreateTimer();
            _menuShortcut.Interval = TimeSpan.FromMilliseconds(50);
            _menuShortcut.Tick += (_, _) => PollMenuShortcut();
            SettingsStore.Changed += OnSettingsChanged;
            _controllerMapping = new GameControllerMapping(DispatcherQueue, () => ShellPageControl.GameMenuOpen);
            ClipRecorder.Start();
            Services.Library.PlayStats.Start(DispatcherQueue);

            SetupPageControl.ReturnToDesktopRequested += (_, _) => LeaveToDesktop();
            SetupPageControl.LivingRoomRequested += (_, _) => { ShowShell(); ShellPageControl.HandPowerBackForLivingRoom(); };
            ShellPageControl.ExitToDesktopRequested += (_, _) => LeaveToDesktop();
            OnboardingPageControl.Completed += FinishOnboarding;
            AppWindow.Closing += (_, _) => ShutDown();

            AllyButtons.Pressed += OnAllyButton;
            CommandCenterBridge.MenuRequested += OnWidgetMenuRequested;
            AllyButtons.Start();
            AllyLighting.Start();
            if (Services.Sleep.SleepEngineMode.Upstream)
            {
                Services.Sleep.SleepCoordinator.Init(DispatcherQueue);
                Services.Sleep.Hibernation.Init();
                Services.Sleep.PowerButtonService.Start(DispatcherQueue);
            }
        }

        /// <summary>Show the launcher, optionally on a tab ("home", "library", ...).</summary>
        public void ShowShell(string? tab = null)
        {
            PrepareFullScreen();
            SetupPageControl.Hide();
            if (!SettingsStore.Data.OnboardingCompleted)
            {
                ShellPageControl.Visibility = Visibility.Collapsed;
                OnboardingPageControl.Show();
                return;
            }

            tab ??= App.StartTab;
            App.StartTab = null;
            OnboardingPageControl.Hide();
            ShellPageControl.Visibility = Visibility.Visible;
            ShellPageControl.Activate();
            if (tab != null) ShellPageControl.GoTo(tab);
            UpdateLauncherForeground();
            UpdateMenuShortcut();
        }

        private void UpdateLauncherForeground() => ShellPageControl.SetLauncherForeground(GameSession.IsForeground(_hwnd));

        private void OnSettingsChanged() => DispatcherQueue.TryEnqueue(() =>
        {
            if (_shuttingDown) return;
            UpdateMenuShortcut();
            ApplyLivingRoomDisplay();
        });

        private void UpdateMenuShortcut()
        {
            bool ready = !_shuttingDown && SettingsStore.Data.OnboardingCompleted;
            bool enabled = ready && SettingsStore.Data.InGameMenu;
            if (ready && DeviceProfile.IsLivingRoom) _keyboardShortcuts.Enable();
            else _keyboardShortcuts.Dispose();
            ApplyWindowsShortcuts(enabled && (SettingsStore.Data.SuppressOverlayGameBar ?? (DeviceProfile.IsLivingRoom || SettingsStore.Data.XboxButtonMenu)));
            if (enabled == _menuShortcut.IsRunning) return;
            _menuPress.Reset();
            _xboxTap.Reset();
            if (enabled) _menuShortcut.Start();
            else
            {
                _menuShortcut.Stop();
                BackgroundGamepad.SetShortcutActive(false);
            }
        }

        /// <summary>
        /// Windows has a shortcut of its own on each menu button: Game Bar on the Xbox button, and View + Menu
        /// standing in for the Xbox button in apps. The one on Scarlett's menu button is off while Scarlett runs.
        /// </summary>
        private static void ApplyWindowsShortcuts(bool takeOver)
        {
            var data = SettingsStore.Data;
            int? xboxButton = WindowsControllerShortcuts.Apply(WindowsControllerShortcuts.XboxButton,
                takeOver && data.XboxButtonMenu, data.WindowsXboxButtonBefore);
            int? viewAndMenu = WindowsControllerShortcuts.Apply(WindowsControllerShortcuts.ViewAndMenu,
                takeOver && !data.XboxButtonMenu, data.WindowsViewAndMenuBefore);
            if (xboxButton == data.WindowsXboxButtonBefore && viewAndMenu == data.WindowsViewAndMenuBefore) return;
            data.WindowsXboxButtonBefore = xboxButton;
            data.WindowsViewAndMenuBefore = viewAndMenu;
            SettingsStore.Save();
        }

        private void PollMenuShortcut()
        {
            bool xboxButton = SettingsStore.Data.XboxButtonMenu;
            bool listenForChord = !GameSession.IsForeground(_hwnd) || ShellPageControl.GameMenuOpen;
            BackgroundGamepad.SetShortcutActive(listenForChord && !xboxButton);
            if (!listenForChord || xboxButton) _menuPress.Reset();
            if (!xboxButton) _xboxTap.Reset();
            if (!xboxButton && !listenForChord) return;
            // One menu button at a time: a tap of the Xbox button, or View and Menu pressed together.
            bool pressed = xboxButton
                ? _xboxTap.Poll(ControllerInput.IsXboxButtonDown(), Environment.TickCount64)
                : _menuPress.Poll(ControllerInput.IsMenuChordDown());
            if (pressed) HandleMenuRequest(allowHomeOverlay: xboxButton);
        }

        private void FinishOnboarding()
        {
            App.StartTab = null;
            ShellPageControl.ApplyOnboardingPreferences(OnboardingPageControl.EpicLinked);
            ShowShell("home");
            ShellPageControl.HandPowerBackForLivingRoom();
        }

        public void RefitToDisplay()
        {
            if (_shuttingDown) return;
            if (AppWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            PrepareFullScreen();
        }
        public void CheckFullScreenSoon(string why)
        {
            if (!_shuttingDown && GameSession.IsForeground(_hwnd) && AppWindow.Presenter?.Kind != AppWindowPresenterKind.FullScreen)
            {
                DebugLogger.Log($"[Display] restoring full screen: {why}");
                PrepareFullScreen();
            }
        }

        private void PrepareFullScreen()
        {
            ApplyLivingRoomDisplay();
            if (AppWindow.Presenter?.Kind != AppWindowPresenterKind.FullScreen)
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            Activate();
        }

        private void ApplyLivingRoomDisplay()
        {
            if (!DeviceProfile.IsLivingRoom) { _displayApplied = null; return; }
            ulong requested = SettingsStore.Data.LivingRoomDisplay;
            if (requested == _displayApplied) return;
            var display = requested == 0 ? DisplayArea.Primary
                : DisplayArea.FindAll().FirstOrDefault(area => area.DisplayId.Value == requested);
            if (display == null) return;
            _displayApplied = requested;
            if (DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest)?.DisplayId.Value == display.DisplayId.Value) return;
            bool fullScreen = AppWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
            try
            {
                if (fullScreen) AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
                var bounds = display.WorkArea;
                AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.X, bounds.Y,
                    Math.Min(bounds.Width, 1000), Math.Min(bounds.Height, 700)));
            }
            catch (Exception ex) { DebugLogger.Log($"[Display] could not move Scarlett: {ex.Message}"); }
            finally { if (fullScreen) AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen); }
        }

        /// <summary>Explain what's missing before Scarlett can be the Xbox mode home screen.</summary>
        public void ShowSetup(XboxModeProblem problem)
        {
            ShellPageControl.Deactivate();
            ShellPageControl.Visibility = Visibility.Collapsed;
            OnboardingPageControl.Hide();
            PrepareFullScreen();
            SetupPageControl.Show(problem);
        }

        /// <summary>Windows relaunched the home app, or Game Bar's Home / Library was pressed, while we're running.</summary>
        public void Reactivate(string? tab = null)
        {
            // A dev preview runs on the desktop of whatever PC it's on, so Xbox mode's state there says nothing.
            if (SettingsStore.Data.OnboardingCompleted && !XboxMode.IsOn && !DeviceProfile.IsLivingRoom && !DevPreview.Active
                && XboxMode.Problem() is var problem && problem != XboxModeProblem.None)
            {
                ShowSetup(problem);
                return;
            }
            ShowShell(tab);
        }

        /// <summary>Stop everything that polls or owns windows; called before the process exits.</summary>
        public void ShutDown()
        {
            if (_shuttingDown) return;
            _shuttingDown = true;
            if (Services.Sleep.SleepEngineMode.Upstream)
            {
                Services.Sleep.SleepCoordinator.ShutDown();
                Services.Sleep.Hibernation.ShutDown();
                Services.Sleep.PowerButtonService.Stop("Scarlett is closing");
            }
            SettingsStore.Changed -= OnSettingsChanged;
            AllyButtons.Pressed -= OnAllyButton;
            CommandCenterBridge.MenuRequested -= OnWidgetMenuRequested;
            _menuShortcut.Stop();
            _keyboardShortcuts.Dispose();
            BackgroundGamepad.SetShortcutActive(false);
            ApplyWindowsShortcuts(takeOver: false);
            ShellPageControl.CloseGameMenuWindow();
            ShellPageControl.CloseLoadingSurface();
            ShellPageControl.Deactivate();
            SetupPageControl.Hide();
            OnboardingPageControl.Hide();
            _controllerMapping.Dispose();
            ForegroundMonitor.Changed -= UpdateLauncherForeground;
            ForegroundMonitor.Stop();
        }

        /// <summary>Leave Xbox mode if it's on (Windows asks the user to confirm), then quit.</summary>
        private async void LeaveToDesktop()
        {
            if (_leaving) return;
            _leaving = true;
            try
            {
                if (XboxMode.IsOn && !await LeaveXboxModeAsync()) return; // the user chose to stay
                ShutDown();
                ShowWindow(_hwnd, 0 /* SW_HIDE */);
                App.ExitApp();
            }
            finally { _leaving = false; }
        }

        private static async Task<bool> LeaveXboxModeAsync()
        {
            var off = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check() { if (!XboxMode.IsOn) off.TrySetResult(true); }
            XboxMode.Changed += Check;
            try
            {
                XboxMode.Leave();
                var finished = await Task.WhenAny(off.Task, Task.Delay(TimeSpan.FromSeconds(30)));
                return finished == off.Task;
            }
            finally { XboxMode.Changed -= Check; }
        }

        // ── ROG Xbox Ally buttons ─────────────────────────────────────────────

        private void OnAllyButton(byte code)
        {
            if (!SettingsStore.Data.OnboardingCompleted) return;
            // On a Legion Go the two Legion buttons belong to Legion Space while it runs: it opens itself on them,
            // and Scarlett taking the screen right after would fight it. They are Scarlett's once it is in control.
            if (LegionModel.Current != null && !PowerService.ScarlettControl) return;
            // The dedicated Command Center button opens native Quick Access when Scarlett controls the device.
            if (code == AllyButtons.CommandCenterPress && !DeviceProfile.IsLivingRoom && PowerService.ScarlettControl)
            {
                DispatcherQueue.TryEnqueue(() => HandleMenuRequest(allowHomeOverlay: true));
                return;
            }

            // The Ally's Library button opens Scarlett's Library. Other apps may react to the same press and
            // grab the screen, so take the foreground back a moment later too.
            if (code != AllyButtons.LibraryPress && code != AllyButtons.LegacyAcPress) return;
            App.ShowTabFromRedirect("library");
            _ = Task.Delay(700).ContinueWith(_ => App.ShowTabFromRedirect("library"));
        }

        private void OnWidgetMenuRequested()
        {
            if (DeviceProfile.IsLivingRoom) HandleMenuRequest(allowHomeOverlay: false);
            else OnAllyButton(AllyButtons.CommandCenterPress);
        }

        private void ReturnLivingRoomHome()
        {
            if (_shuttingDown || !DeviceProfile.IsLivingRoom) return;
            ShowShell("home");
            App.ForceForeground();
        }

        private void HandleMenuRequest(bool allowHomeOverlay, bool keyboard = false)
        {
            if (Services.Sleep.SleepCoordinator.Active || !SettingsStore.Data.OnboardingCompleted || _shuttingDown) return;
            if (!SettingsStore.Data.InGameMenu) return;
            bool atHome = GameSession.IsForeground(_hwnd);
            if (atHome && ShellPageControl.TryOpenTourMenu()) return;
            if (ShellPageControl.GameMenuOpen) { ShellPageControl.ResumeFromMenu(); return; }
            if (ShellPageControl.GameStarting || _menuOpening) return;

            var target = LaunchMonitor.Foreground;
            var game = PowerService.GameForForegroundProcess(GameSession.ForegroundProcessId);
            if (target != LaunchMonitor.Foreground) return;
            if (game != null)
            {
                OpenGameMenu(game, target, preferKeyboard: keyboard);
                return;
            }
            if (allowHomeOverlay) ShellPageControl.OpenQuickAccess(atHome ? IntPtr.Zero : target);
            else if (!atHome) ReturnLivingRoomHome();
        }

        private async void OpenGameMenu(Game game, IntPtr hwnd, bool preferKeyboard)
        {
            if (_menuOpening) return;
            _menuOpening = true;
            bool paused = false;
            bool allowFreeze = false;
            try
            {
                if (SettingsStore.Data.InGameMenuPause)
                    (paused, allowFreeze) = await Task.Run(() =>
                    {
                        if (!GameSession.IsForeground(hwnd)) return (false, false);
                        if (QuickResume.Blocker(game) == null) return (false, true);
                        GameSession.TapKey(GameSession.VkEscape);
                        return (true, false);
                    });
                if (!GameSession.IsForeground(hwnd)) return;
                ShellPageControl.OpenGameMenu(game, hwnd, paused, allowFreeze, preferKeyboard);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[GameMenu] open failed: {ex}");
                if (paused && GameSession.IsForeground(hwnd)) await Task.Run(() => GameSession.TapKey(GameSession.VkEscape));
            }
            finally { _menuOpening = false; }
        }
    }
}
