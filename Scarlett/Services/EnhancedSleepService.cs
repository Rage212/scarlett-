using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Scarlett.Services
{
    /// <summary>Coordinates one interactive Modern Standby cycle on the UI dispatcher.</summary>
    internal static class EnhancedSleepService
    {
        private static readonly EnhancedSleepCycle Cycle = new();
        private static DispatcherQueue? _dispatcher;
        private static DispatcherQueueTimer? _watchdog;
        private static Func<(Game? Game, bool Paused)>? _closeGameMenu;
        private static string? _gameKey;
        private static SleepDiagnosticWake? _diagnosticWake;
        private static volatile bool _locked;
        private static volatile bool _displayOff;
        private static IntPtr _lastForegroundWindow;
        private static bool _quiet;

        internal static bool Quiet => System.Threading.Volatile.Read(ref _quiet);

        private static void UpdateBackgroundActivity()
        {
            bool quiet = _displayOff && SettingsStore.Data.EnhancedSleep;
            if (quiet == Quiet) return;
            System.Threading.Volatile.Write(ref _quiet, quiet);
            ClipRecorder.SetDisplaySleeping(quiet);
            QuickResume.SetDisplaySleeping(quiet);
            OverlayService.Changed();
        }

        internal static void Init(DispatcherQueue dispatcher, Func<(Game? Game, bool Paused)> closeGameMenu)
        {
            if (_dispatcher != null) return;
            _dispatcher = dispatcher;
            _closeGameMenu = closeGameMenu;
            _watchdog = dispatcher.CreateTimer();
            _watchdog.IsRepeating = false;
            _watchdog.Interval = TimeSpan.FromSeconds(5);
            _watchdog.Tick += (_, _) => AbortRequest("no display-off confirmation from Windows");
            ForegroundMonitor.Changed += OnFocusChanged;
            RememberForeground();
        }

        internal static void RequestSleep(Game? game = null, bool paused = false)
        {
            if (!SettingsStore.Data.EnhancedSleep || _dispatcher == null)
            {
                PowerActions.LegacySleep();
                return;
            }

            int pid = GameSession.ForegroundProcessId;
            if (_dispatcher.HasThreadAccess) BeginRequest(game, paused, pid);
            else _dispatcher.TryEnqueue(() => BeginRequest(game, paused, pid));
        }

        private static void BeginRequest(Game? game, bool paused, int pid)
        {
            if (!SettingsStore.Data.EnhancedSleep) { PowerActions.LegacySleep(); return; }
            if (!Cycle.Begin()) return;
            _diagnosticWake = null;
            Trace($"sleep requested (foreground PID {pid})");
            Capture(game, paused, pid);
            _watchdog?.Start();
            // Modern Standby starts with the screen-off phase. Leave entry into the low-power phase to Windows.
            if (!PowerActions.RequestDisplayOff())
                AbortRequest($"display-off request failed (Win32 {Marshal.GetLastWin32Error()})");
        }

        internal static void OnDisplay(bool on, int foregroundPid)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                _displayOff = !on;
                UpdateBackgroundActivity();
                if (!SettingsStore.Data.EnhancedSleep && !Cycle.Busy) return;
                Trace(on ? "display on" : "display off");
                if (on)
                {
                    _diagnosticWake = SleepDiagnostics.DisplayOn() ?? _diagnosticWake;
                    Cycle.ScreenOn();
                    RestoreIfReady();
                    return;
                }

                _diagnosticWake = null;
                SleepDiagnostics.DisplayOff();
                _watchdog?.Stop();
                if (Cycle.ScreenOff() && SettingsStore.Data.EnhancedSleep)
                    Capture(null, false, foregroundPid, fromDisplayEvent: true);
            });
        }

        internal static void OnPowerBroadcast(bool waking)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                if (!SettingsStore.Data.EnhancedSleep && !Cycle.Busy) return;
                Trace(waking ? "Windows reported automatic wake" : "Windows reported system suspend");
                if (!waking) SleepDiagnostics.MarkSuspend();
                // Automatic wake can be for background work. Only display-on permits an interactive restore.
            });
        }

        internal static void OnSessionLock(bool locked)
        {
            _dispatcher?.TryEnqueue(() =>
            {
                _locked = locked;
                Cycle.SetLocked(locked);
                if (!SettingsStore.Data.EnhancedSleep && !Cycle.Busy) return;
                Trace(locked ? "session locked" : "session unlocked");
                if (!locked) RestoreIfReady();
            });
        }

        internal static void OnSettingChanged()
        {
            Trace(SettingsStore.Data.EnhancedSleep ? "enabled" : "disabled");
            UpdateBackgroundActivity();
            if (!SettingsStore.Data.EnhancedSleep)
            {
                _lastForegroundWindow = IntPtr.Zero;
                SleepDiagnostics.CancelDisplayObservation();
                _diagnosticWake = null;
            }
            else RememberForeground();
        }

        private static void OnFocusChanged()
        {
            if (Cycle.Busy) RestoreIfReady();
            RememberForeground();
        }

        private static void RememberForeground()
        {
            if (!SettingsStore.Data.EnhancedSleep || _locked || _displayOff) return;
            var window = LaunchMonitor.Foreground;
            if (window != IntPtr.Zero && InteractiveDesktop()) _lastForegroundWindow = window;
        }

        private static void Capture(Game? game, bool paused, int pid, bool fromDisplayEvent = false)
        {
            try
            {
                if (game == null && _closeGameMenu != null)
                    (game, paused) = _closeGameMenu();

                // The lock screen can take focus just before the display-off notification on a power-button press.
                if (game == null && fromDisplayEvent && (_locked || !InteractiveDesktop()))
                {
                    GetWindowThreadProcessId(_lastForegroundWindow, out uint lastPid);
                    pid = (int)lastPid;
                }

                game ??= PowerService.GameForForegroundProcess(pid);
                if (game == null || game.IsApp)
                {
                    Trace($"no supported active game identified (foreground PID {pid})");
                    return;
                }

                var error = QuickResume.SuspendForSleep(game, paused);
                if (error == null) _gameKey = game.Key;
                else Trace($"skipped {game.Name}: {error}");
            }
            catch (Exception ex) { Trace($"game capture failed: {ex}"); }
        }

        private static void AbortRequest(string reason)
        {
            _watchdog?.Stop();
            Cycle.ExpireRequest();
            Trace(reason);
            RestoreIfReady();
        }

        private static async void RestoreIfReady()
        {
            if (!Cycle.Ready || (_gameKey != null && !CanPresent())) return;
            if (!Cycle.TryRestore()) return;
            string? key = _gameKey;
            _gameKey = null;
            var diagnosticWake = _diagnosticWake;
            _diagnosticWake = null;
            long? controllerMs = null;
            try
            {
                if (key == null) return;
                var sw = Stopwatch.StartNew();
                Trace($"restoring {key}");
                var result = await QuickResume.ResumeAsync(key, TimeSpan.Zero, CanPresent, ms => controllerMs = ms);
                SleepDiagnostics.RecordRestore(diagnosticWake, result.HasValue, controllerMs);
                Trace(result.HasValue
                    ? $"restored {key} in {sw.ElapsedMilliseconds} ms"
                    : $"automatic restore did not complete for {key}; check Quick Resume");
                if (result.HasValue) _ = System.Threading.Tasks.Task.Run(LogAudioStatus);
            }
            catch (Exception ex)
            {
                SleepDiagnostics.RecordRestore(diagnosticWake, false, controllerMs);
                Trace($"restore failed for {key}: {ex}");
            }
            finally { Cycle.Finish(); }
        }

        private static bool CanPresent() => !_displayOff && !_locked && InteractiveDesktop();

        private static bool InteractiveDesktop()
        {
            var desktop = OpenInputDesktop(0, false, 0x0001 /* DESKTOP_READOBJECTS */);
            if (desktop == IntPtr.Zero) return false;
            try
            {
                var name = new StringBuilder(64);
                return GetUserObjectInformation(desktop, 2 /* UOI_NAME */, name, 128, out _) &&
                    name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseDesktop(desktop); }
        }

        private static void LogAudioStatus()
        {
            try { Trace(AudioOutput.Current == null ? "no default playback endpoint after resume" : "Windows default playback endpoint available after resume"); }
            catch (Exception ex) { Trace($"could not query the playback endpoint: {ex.Message}"); }
        }

        private static void Trace(string message) => DebugLogger.Log($"[EnhancedSleep] {DateTimeOffset.Now:O} {message}");

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, uint bytes, out uint needed);
    }
}
