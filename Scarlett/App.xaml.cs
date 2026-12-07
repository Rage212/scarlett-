using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Scarlett
{
    public partial class App : Application
    {
        private static MainWindow? _window;
        private static DispatcherQueue? _ui;
        private readonly bool _openedFromLink;
        private bool _startupFinished;

        /// <param name="openedFromLink">Opened through a scarlett-fork:// link: show Scarlett where it is instead of switching to Xbox mode.</param>
        public App(bool openedFromLink = false)
        {
            _openedFromLink = openedFromLink;
            UnhandledException += (_, e) =>
            {
                DebugLogger.Log($"[CRASH/WinUI] 0x{e.Exception.HResult:X8} {e.Exception}");
                e.Handled = _startupFinished;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => DebugLogger.Log($"[CRASH/domain] {e.ExceptionObject}");
            TaskScheduler.UnobservedTaskException += (_, e) => { DebugLogger.Log($"[CRASH/task] {e.Exception}"); e.SetObserved(); };

            DebugLogger.Log("[Startup] loading application XAML");
            InitializeComponent();
            DebugLogger.Log("[Startup] application XAML loaded");
        }

        /// <summary>The launcher window's handle (for keeping it on top while a game starts).</summary>
        public static IntPtr MainHwnd { get; set; }

        /// <summary>Tab to open at startup (from Game Bar's Home / Library buttons).</summary>
        public static string? StartTab { get; set; }

        /// <summary>Set while the game loading screen is up: taking the foreground must not drop always-on-top.</summary>
        public static bool KeepOnTop { get; set; }

        protected override async void OnLaunched(LaunchActivatedEventArgs args)
        {
            try
            {
                await LaunchAsync();
                _startupFinished = true;
                if (SettingsStore.Data.LauncherStartupSound && SettingsStore.Data.Sounds)
                    UiSound.Play(ElementSoundKind.Show);
                DebugLogger.Log("[Startup] launch completed");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Startup] launch failed: 0x{ex.HResult:X8} {ex}");
                throw;
            }
        }

        private async Task LaunchAsync()
        {
            DebugLogger.Log("[Startup] starting launcher");
            PowerService.RestoreDesktopPreviewPlan();
            XboxMode.Watch();
            bool inXboxMode = XboxMode.IsOn;
            DebugLogger.Log($"[App] launched: xboxMode={inXboxMode} link={_openedFromLink}");

            bool devSkip = !inXboxMode && !_openedFromLink && (DevLoopSkipsXboxMode() || DevPreview.Active);
            if (!SettingsStore.Data.OnboardingCompleted)
            {
                // First run, usually opened from Scarlett Setup: come to the front, then let setup close.
                var first = CreateWindow();
                first.ShowShell();
                TakeForeground(first);
                SignalSetupShown();
                return;
            }

            // Started from the desktop: Scarlett lives in Xbox mode, so switch to it and let Windows relaunch us there.
            bool livingRoom = DeviceProfile.IsLivingRoom;
            if (!inXboxMode && !_openedFromLink && !devSkip && !livingRoom)
            {
                var problem = XboxMode.Problem();
                if (problem != XboxModeProblem.None)
                {
                    var setup = CreateWindow();
                    setup.ShowSetup(problem);
                    TakeForeground(setup);
                    SignalSetupShown();
                    return;
                }

                await XboxMode.MakeSureGameBarIsRunningAsync();
                XboxMode.CloseFocusStealers();
                SignalSetupShown(); // Windows' Xbox mode prompt comes up next
                XboxMode.Enter(); // blocks until the user answers Windows' prompt; either way this instance is done
                ExitApp();
                return;
            }

            var window = CreateWindow();
            window.ShowShell();
            if (_openedFromLink || livingRoom) TakeForeground(window);
            SignalSetupShown();
        }

        /// <summary>
        /// Scarlett Setup waits on this event after "Open Scarlett" so it stays on screen until our window is up;
        /// closing earlier dropped the user into whatever was behind setup (the Xbox app, in Xbox mode).
        /// </summary>
        private static void SignalSetupShown()
        {
            try
            {
                if (System.Threading.EventWaitHandle.TryOpenExisting(@"Local\ScarlettFork.Shown", out var shown))
                    using (shown) shown.Set();
            }
            catch (Exception ex) { DebugLogger.Log($"[App] setup signal failed: {ex.Message}"); }
        }

        private MainWindow CreateWindow()
        {
            ElementSoundPlayer.State = SettingsStore.Data.Sounds ? ElementSoundPlayerState.On : ElementSoundPlayerState.Off;
            DebugLogger.Log("[Startup] creating main window");
            _window = new MainWindow();
            _ui = _window.DispatcherQueue;
            DebugLogger.Log("[Startup] main window created");

            try
            {
                Appearance.AttachResources(Resources, AppearanceResources.Entries);
                var appearance = SettingsStore.Data;
                Appearance.Apply(appearance.Colourway, appearance.CustomThemeJson);
                DebugLogger.Log("[Startup] appearance initialized");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Appearance] saved theme initialization failed: 0x{ex.HResult:X8} {ex}");
            }

            _window.Activate();
            return _window;
        }

        /// <summary>
        /// scripts/ally.sh writes LocalState\dev-skip-fse just before a test launch so the app opens on the
        /// desktop instead of asking to enter Xbox mode. The flag is single-use and expires after a minute.
        /// </summary>
        private static bool DevLoopSkipsXboxMode()
        {
            try
            {
                var flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-skip-fse");
                if (!File.Exists(flag)) return false;
                bool recent = DateTime.UtcNow - File.GetLastWriteTimeUtc(flag) < TimeSpan.FromMinutes(1);
                File.Delete(flag);
                return recent;
            }
            catch { return false; }
        }

        /// <summary>A scarlett-fork:// link while running: show the launcher and come to the front.</summary>
        public static void ShowFromLink() => OnUi(w => { w.ShowShell(); TakeForeground(w); });

        /// <summary>Game Bar Home / Library (or Windows relaunching the home app) while running: show that tab.</summary>
        public static void ShowTabFromRedirect(string tab)
        {
            DebugLogger.Log($"[App] show tab {tab}");
            OnUi(w => { w.Reactivate(tab); TakeForeground(w); });
        }

        public static void ForceForeground()
        {
            if (_window != null) TakeForeground(_window);
        }

        public static void ExitApp()
        {
            DebugLogger.Log("[App] exit");
            try { _window?.ShutDown(); } catch { }
            XboxMode.StopWatching();
            Environment.Exit(0);
        }

        /// <summary>Close Scarlett and start it again, e.g. to show a newly picked language.</summary>
        public static void RestartApp()
        {
            DebugLogger.Log("[App] restart");
            try { _window?.ShutDown(); } catch { }
            XboxMode.StopWatching();
            // Only returns if Windows couldn't restart Scarlett; quit then, as switching to desktop does.
            var failure = Microsoft.Windows.AppLifecycle.AppInstance.Restart("");
            DebugLogger.Log($"[App] restart failed: {failure}");
            Environment.Exit(0);
        }

        public static void RefitMainWindow() => OnUi(w => w.RefitToDisplay());
        public static void CheckMainWindowFullScreen(string why) => OnUi(w => w.CheckFullScreenSoon(why));

        private static void OnUi(Action<MainWindow> action) =>
            _ui?.TryEnqueue(() => { if (_window != null) action(_window); });

        // ── Taking the foreground ─────────────────────────────────────────────
        // Windows only lets the process that received the last input take the foreground. Sending a
        // harmless Alt tap first satisfies that rule; if it still fails, briefly raising the window to the
        // topmost band puts it above everything else.

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        private static readonly IntPtr Topmost = new(-1), NotTopmost = new(-2);
        private const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10, Show = 0x40;
        private const byte VkAlt = 0x12;
        private const uint KeyUp = 0x2;

        private static void TakeForeground(Window window)
        {
            try
            {
                IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                if (hwnd == IntPtr.Zero) return;

                if (!IsWindowVisible(hwnd)) ShowWindow(hwnd, 5 /* SW_SHOW */);
                if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);

                keybd_event(VkAlt, 0, 0, UIntPtr.Zero);
                keybd_event(VkAlt, 0, KeyUp, UIntPtr.Zero);
                if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return;

                SetWindowPos(hwnd, Topmost, 0, 0, 0, 0, NoMove | NoSize | Show);
                if (!KeepOnTop) SetWindowPos(hwnd, NotTopmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                DebugLogger.Log($"[App] foreground after fallback: {GetForegroundWindow() == hwnd}");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[App] taking the foreground failed: {ex.Message}");
            }
        }
    }
}
