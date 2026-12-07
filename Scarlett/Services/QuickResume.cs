using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// Quick Resume: freeze a game's processes and push their memory out to the page file, so the RAM is
    /// free for the game you play next. Resuming unfreezes it; Windows reads the memory back as the game
    /// touches it. Survives sleep (and hibernate), not a restart.
    /// How many fit depends on memory, not a count: a frozen game still holds its memory commitment
    /// (RAM + page file). Scarlett keeps <see cref="ReserveBytes"/> of that free for the game you play next;
    /// when it would drop below, the oldest suspended games are unfrozen and asked to quit (they save).
    /// </summary>
    public static class QuickResume
    {
        /// <summary>Commit kept free for the next game (big games commit 8–10 GB).</summary>
        public const long ReserveBytes = 10L << 30;

        public static event Action? Changed;

        private static Microsoft.UI.Dispatching.DispatcherQueue? _ui;
        private static readonly Dictionary<SuspendedGame, List<IDisposable>> SleepFreezes = new();
        private static string? _resumingKey;
        internal static string? InputGameKey { get; private set; }
        // A pending device notification per game. True means the built-in controller needs to be cycled.
        private static readonly Dictionary<string, bool> _missedDevices = new();
        private static bool _displayOff;
        private static long? _wakeAt;
        private static (IntPtr Window, long At) _lastBuiltInArrival;
        private static readonly TimeSpan WakeDeviceWindow = TimeSpan.FromSeconds(3);

        private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _watch;

        /// <summary>
        /// Also starts watching suspended games: one that ends without Scarlett (Windows or the game's own launcher closed
        /// it, it crashed when thawed for sleep…) leaves Quick Resume within a few seconds instead of lingering there.
        /// </summary>
        public static void Init(Microsoft.UI.Dispatching.DispatcherQueue ui)
        {
            _ui = ui;
            if (_watch != null) return;
            Gamepad.GamepadAdded += (_, gamepad) => OnGamepadChanged(gamepad, arrived: true);
            Gamepad.GamepadRemoved += (_, gamepad) => OnGamepadChanged(gamepad, arrived: false);
            _watch = ui.CreateTimer();
            _watch.Interval = TimeSpan.FromSeconds(3);
            _watch.IsRepeating = true;
            _watch.Tick += (_, _) => { if (SettingsStore.Data.Suspended.Count > 0) Prune(); };
            _watch.Start();
        }

        internal static void SetDisplaySleeping(bool sleeping)
        {
            if (sleeping) _watch?.Stop();
            else _watch?.Start();
        }

        /// <summary>Generic device changes only need a window notification, except around standby.</summary>
        public static void OnDevicesChanged()
        {
            _ui?.TryEnqueue(() =>
            {
                // Modern Standby can deliver device notifications on either side of display wake.
                bool waking = _displayOff || (_wakeAt is long wake && Stopwatch.GetElapsedTime(wake) < WakeDeviceWindow);
                MarkMissedDevices(reconnect: waking, generic: true);
            });
        }

        public static void OnSystemWake() => _ui?.TryEnqueue(() => _wakeAt = Stopwatch.GetTimestamp());

        private static void OnGamepadChanged(Gamepad gamepad, bool arrived)
        {
            var at = Stopwatch.GetTimestamp();
            var foreground = arrived ? LaunchMonitor.Foreground : IntPtr.Zero;
            bool builtIn = IsBuiltIn(gamepad);
            _ui?.TryEnqueue(() =>
            {
                if (arrived && builtIn) _lastBuiltInArrival = (foreground, at);
                // External and virtual gamepads should never trigger a reset of the built-in controller.
                MarkMissedDevices(reconnect: builtIn);
            });
        }

        private static bool IsBuiltIn(Gamepad gamepad)
        {
            try
            {
                var raw = RawGameController.FromGameController(gamepad);
                return raw != null && AllyController.IsBuiltInGamepad(raw.HardwareVendorId, raw.HardwareProductId);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[QuickResume] could not identify a changed gamepad: {ex.Message}");
                return false;
            }
        }

        private static void MarkMissedDevices(bool reconnect, bool generic = false)
        {
            foreach (var entry in SettingsStore.Data.Suspended)
            {
                // A generic notification could be for audio, USB or another gamepad.
                if (reconnect && (!generic || !entry.EnhancedSleep)) _missedDevices[entry.Key] = true;
                else _missedDevices.TryAdd(entry.Key, false);
            }
        }

        /// <summary>
        /// The game was frozen while the controller disconnected and came back (sleep). Steam Input, which runs inside the
        /// game, doesn't recover from missing that: the game ignores the controller until it sees a reconnect while
        /// running. Give the game focus during the resume transition, then cycle the built-in controller before
        /// unpausing it. Without the Ally's controller chip, repeat the device change to the game's windows.
        /// </summary>
        private static async Task ReconnectController(SuspendedGame entry)
        {
            var sw = Stopwatch.StartNew();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Gamepad.GamepadAdded += GamepadAdded;
            try
            {
                if (await Task.Run(AllyController.Reconnect))
                {
                    // The firmware acknowledges enabling the controller before Windows finishes adding the gamepad.
                    bool arrived = await Task.WhenAny(ready.Task, Task.Delay(1000)) == ready.Task;
                    GameControllerMapping.Rewrite();
                    if (!arrived) NudgeDevices(entry);
                    DebugLogger.Log($"[QuickResume] {entry.Name}: controller enabled in {sw.ElapsedMilliseconds} ms, confirmed gamepad arrival={arrived}");
                }
                else NudgeDevices(entry);
            }
            finally { Gamepad.GamepadAdded -= GamepadAdded; }

            void GamepadAdded(object? sender, Gamepad gamepad)
            {
                if (IsBuiltIn(gamepad)) ready.TrySetResult();
            }
        }

        /// <summary>Repeat "devices changed" to every window of the game (also its hidden message windows).</summary>
        private static void NudgeDevices(SuspendedGame entry)
        {
            var pids = new HashSet<uint>(entry.Pids.Select(p => (uint)p));
            int n = 0;
            EnumWindows((h, _) => { if (Owned(h)) { PostMessage(h, 0x0219, (IntPtr)0x0007, IntPtr.Zero); n++; } return true; }, IntPtr.Zero);
            IntPtr child = IntPtr.Zero;
            while ((child = FindWindowEx((IntPtr)(-3) /*HWND_MESSAGE*/, child, null, null)) != IntPtr.Zero)
                if (Owned(child)) { PostMessage(child, 0x0219, (IntPtr)0x0007, IntPtr.Zero); n++; }
            DebugLogger.Log($"[QuickResume] {entry.Name} missed a device change while frozen; told {n} of its windows that devices changed");

            bool Owned(IntPtr h) { GetWindowThreadProcessId(h, out uint pid); return pids.Contains(pid); }
        }

        public static void OnDisplay(bool on)
        {
            _ui?.TryEnqueue(() =>
            {
                if (on && _displayOff) _wakeAt = Stopwatch.GetTimestamp();
                _displayOff = !on;
            });
        }

        public static IReadOnlyList<SuspendedGame> Games => SettingsStore.Data.Suspended;
        internal static bool HasSuspendedGames => SettingsStore.Data.Suspended.Any(AnyAlive);

        public static bool IsSuspended(string key) => SettingsStore.Data.Suspended.Any(s => s.Key == key);

        /// <summary>Drop entries whose processes are gone (Scarlett restarted after a reboot, game killed…).</summary>
        public static void Prune()
        {
            var list = SettingsStore.Data.Suspended;
            int before = list.Count;
            var seen = new HashSet<string>();
            list.RemoveAll(s => !seen.Add(s.Key)); // one entry per game (older builds could add a game twice)
            list.RemoveAll(s =>
            {
                if (_resumingKey == s.Key) return false;
                bool alive = AnyAlive(s);
                if (alive && (!s.EnhancedSleep || SleepFreezes.ContainsKey(s) || s.ResumedPids.Count != 0)) return false;
                ReleaseSleepFreeze(s);
                DebugLogger.Log(alive
                    ? $"[EnhancedSleep] cleared stale freeze for {s.Name} after Scarlett restarted"
                    : $"[QuickResume] {s.Name} ended while suspended; removed from Quick Resume");
                _missedDevices.Remove(s.Key);
                return true;
            });
            if (list.Count != before) { SettingsStore.SaveQuickResume(); Changed?.Invoke(); }
        }

        /// <summary>Why this game can't be suspended, or null if it can.</summary>
        public static string? Blocker(Game g)
        {
            if (SettingsStore.Data.NoSuspend.Contains(g.Key)) return "You turned Quick Resume off for this game";
            var dir = g.InstallDir;
            if (dir != null && Directory.Exists(dir))
            {
                try
                {
                    foreach (var d in Directory.EnumerateDirectories(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }))
                    {
                        var n = Path.GetFileName(d);
                        if (n.Contains("EasyAntiCheat", StringComparison.OrdinalIgnoreCase) || n.Contains("BattlEye", StringComparison.OrdinalIgnoreCase))
                            return "It uses anti-cheat, which can treat a frozen game as tampering";
                    }
                }
                catch { }
            }
            return null;
        }

        /// <summary>Freeze the game and page it out. Returns an error, or null on success.</summary>
        public static string? Suspend(Game g, bool paused)
        {
            if (Blocker(g) is string why) return why;
            if (_resumingKey == g.Key) return "The game is already resuming";
            if (IsSuspended(g.Key)) return null;
            var pids = PowerService.GameProcessIds(g);
            if (pids.Count == 0) return "The game isn't running";

            Prune();

            // Fullscreen games often keep their window "always on top". A frozen game can't let go of that, so
            // it would stay over Scarlett: ask it to drop it first (asynchronously, never blocking Scarlett).
            var top = GameSession.MainWindow(g);
            if (top != IntPtr.Zero && (GetWindowLong(top, -20 /*GWL_EXSTYLE*/) & 0x8 /*WS_EX_TOPMOST*/) != 0)
            {
                SetWindowPos(top, (IntPtr)(-2) /*HWND_NOTOPMOST*/, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x4000 /*NOSIZE|NOMOVE|NOACTIVATE|ASYNCWINDOWPOS*/);
                System.Threading.Thread.Sleep(150);
            }

            var sw = Stopwatch.StartNew();
            var entry = new SuspendedGame { Key = g.Key, Name = g.Name, At = DateTime.Now, Paused = paused };
            long before = 0, after = 0;
            foreach (var pid in pids)
            {
                var h = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_QUERY_INFORMATION | PROCESS_SET_QUOTA, false, (uint)pid);
                if (h == IntPtr.Zero) continue;
                try
                {
                    before += WorkingSet(h);
                    entry.CommitBytes += Commit(h);
                    if (NtSuspendProcess(h) != 0) continue;
                    EmptyWorkingSet(h); // hand the pages to Windows' modified/standby lists → written to the page file
                    after += WorkingSet(h);
                    entry.Pids.Add(pid);
                    entry.Starts.Add(StartTicks(pid));
                }
                finally { CloseHandle(h); }
            }
            if (entry.Pids.Count == 0) return "Windows didn't allow Scarlett to freeze the game";
            entry.FreedBytes = Math.Max(0, before - after);
            entry.Thumb = KeepFrame(g.Key, ClipRecorder.LatestFrame(pids));
            entry.Clip = ClipRecorder.SaveClip(g.Key);
            entry.HeroFrame = entry.Thumb != null ? BlurFrame(entry.Thumb) : null;
            SettingsStore.Data.Suspended.Add(entry);
            SettingsStore.SaveQuickResume();
            DebugLogger.Log($"[QuickResume] suspended {g.Name}: {entry.Pids.Count} processes, working set {before / 1048576} MB → {after / 1048576} MB, commit {entry.CommitBytes / 1048576} MB, in {sw.ElapsedMilliseconds} ms");
            Changed?.Invoke();
            return null; // nothing to make room for yet: that happens when the next game launches
        }

        public static string? FreezeForSleep(Game game, bool inFront) => SuspendForSleep(game, paused: false);

        internal static string? SuspendForSleep(Game game, bool paused)
        {
            if (_resumingKey == game.Key || IsSuspended(game.Key)) return "The game already has a Quick Resume session";
            if (Blocker(game) is string reason) return reason;
            var pids = PowerService.GameProcessIds(game, exactManual: true);
            if (pids.Count == 0) return "The game isn't running";

            var entry = new SuspendedGame
            {
                Key = game.Key, Name = game.Name, At = DateTime.Now, Paused = paused, EnhancedSleep = true,
            };
            var handles = new List<IDisposable>();
            try
            {
                foreach (int pid in pids)
                {
                    long start = StartTicks(pid);
                    if (start == 0) return $"Could not identify process {pid}";
                    var handle = GameSession.TryFreezeProcess((uint)pid);
                    if (handle == null) return $"Windows did not allow Scarlett to freeze process {pid}";
                    handles.Add(handle);
                    if (!SameProcess(pid, start)) return $"Process {pid} changed during capture";
                    entry.Pids.Add(pid);
                    entry.Starts.Add(start);
                }
                SleepFreezes.Add(entry, handles);
                SettingsStore.Data.Suspended.Add(entry);
                SettingsStore.SaveQuickResume();
                Changed?.Invoke();
                DebugLogger.Log($"[EnhancedSleep] froze {game.Name} ({pids.Count} processes)");
                return null;
            }
            finally
            {
                if (!SleepFreezes.ContainsKey(entry))
                    foreach (var handle in handles) handle.Dispose();
            }
        }

        private static bool ReleaseSleepFreeze(SuspendedGame entry)
        {
            if (!SleepFreezes.Remove(entry, out var handles)) return false;
            foreach (var handle in handles) handle.Dispose();
            entry.ResumedPids.AddRange(entry.Pids);
            return true;
        }

        /// <summary>
        /// Memory Windows can still promise (bytes): RAM + the page file at the size it can grow to, minus what
        /// everything holds. A Windows-managed page file grows on its own up to 3× RAM (and 1/8 of the drive),
        /// as long as there's free space on the drive, so its current size isn't the limit.
        /// </summary>
        public static long FreeCommit()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref m)) return long.MaxValue;
            long used = (long)(m.ullTotalPageFile - m.ullAvailPageFile);
            long limit = (long)m.ullTotalPageFile;
            if (AutoPageFile.Value)
            {
                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                    long ram = (long)m.ullTotalPhys;
                    long pfNow = Math.Max(0, (long)m.ullTotalPageFile - ram);
                    long pfMax = Math.Min(3 * ram, drive.TotalSize / 8);
                    pfMax = Math.Min(pfMax, pfNow + Math.Max(0, drive.AvailableFreeSpace - (2L << 30))); // keep 2 GB of disk free
                    limit = ram + Math.Max(pfNow, pfMax);
                }
                catch { }
            }
            return limit - used;
        }

        private static readonly Lazy<bool> AutoPageFile = new(() =>
        {
            try
            {
                using var q = new System.Management.ManagementObjectSearcher("SELECT AutomaticManagedPagefile FROM Win32_ComputerSystem");
                foreach (System.Management.ManagementObject o in q.Get()) return o["AutomaticManagedPagefile"] is bool b && b;
            }
            catch { }
            return false;
        });

        /// <summary>
        /// Keep enough memory free for the game you play next: close the oldest suspended games (they're
        /// unfrozen and asked to quit, so they save) until the reserve is met. Called after suspending and
        /// before launching a game.
        /// </summary>
        public static void MakeRoom()
        {
            Prune();
            if (SettingsStore.Data.Suspended.Count == 0) return;
            long free = FreeCommit();
            DebugLogger.Log($"[QuickResume] before launch: {free / 1048576} MB can still be promised ({SettingsStore.Data.Suspended.Count} suspended)");
            foreach (var oldest in SettingsStore.Data.Suspended.Where(s => !s.EnhancedSleep && s.ResumedPids.Count == 0).OrderBy(s => s.At).ToList())
            {
                if (free >= ReserveBytes) break;
                DebugLogger.Log($"[QuickResume] only {free / 1048576} MB of memory left; closing {oldest.Name} ({oldest.CommitBytes / 1048576} MB)");
                CloseSuspended(oldest);
                if (!IsSuspended(oldest.Key)) free += oldest.CommitBytes;
            }
        }

        /// <summary>Unfreeze and bring it back to the front. Returns how long the window took to respond (ms), or null.</summary>
        /// <param name="minShow">Keep the game behind Scarlett at least this long (for the Quick Resume screen).</param>
        public static async Task<long?> ResumeAsync(string key, TimeSpan minShow = default)
        {
            return await ResumeAsync(key, minShow, canPresent: null);
        }

        internal static async Task<long?> ResumeAsync(string key, TimeSpan minShow, Func<bool>? canPresent, Action<long>? controllerRecovery = null)
        {
            var entry = SettingsStore.Data.Suspended.FirstOrDefault(s => s.Key == key);
            if (entry == null || _resumingKey != null) return null;
            _resumingKey = key;
            try { return await RecoverAsync(entry, minShow, canPresent, controllerRecovery); }
            finally
            {
                InputGameKey = null;
                _resumingKey = null;
                GameControllerMapping.RefreshAfterResume();
            }
        }

        private static async Task<long?> RecoverAsync(SuspendedGame entry, TimeSpan minShow, Func<bool>? canPresent, Action<long>? controllerRecovery)
        {
            var sw = Stopwatch.StartNew();
            if (canPresent?.Invoke() == false) return null;
            var thawStarted = Stopwatch.GetTimestamp();
            if (!Unfreeze(entry))
            {
                DebugLogger.Log($"[QuickResume] could not unfreeze all of {entry.Name}; session retained");
                SettingsStore.SaveQuickResume();
                return null;
            }
            SettingsStore.SaveQuickResume();
            InputGameKey = entry.Key;

            // Windows may hide a frozen window behind a ghost. Keep checking only the processes we thawed.
            var resumed = entry.ResumedProcessIds(SameProcess);
            var hwnd = await Task.Run(async () =>
            {
                var wait = Stopwatch.StartNew();
                while (resumed.Count != 0 && wait.Elapsed < TimeSpan.FromSeconds(30))
                {
                    if (canPresent?.Invoke() == false) return IntPtr.Zero;
                    var visible = GameSession.MainWindow(resumed);
                    var candidate = visible != IntPtr.Zero ? visible : GameSession.MainWindow(resumed, includeHidden: true);
                    if (candidate != IntPtr.Zero &&
                        SendMessageTimeout(candidate, 0 /*WM_NULL*/, IntPtr.Zero, IntPtr.Zero,
                            0x0002 /*SMTO_ABORTIFHUNG*/, 150, out _) != IntPtr.Zero)
                        return candidate;
                    await Task.Delay(125);
                }
                return IntPtr.Zero;
            });

            if (hwnd == IntPtr.Zero || canPresent?.Invoke() == false)
            {
                DebugLogger.Log($"[QuickResume] {entry.Name} has no recoverable foreground window yet; session retained");
                return null;
            }

            bool missedDevices = _missedDevices.TryGetValue(entry.Key, out bool reconnect);
            // Steam Input needs the thawed game to have input focus while the controller reconnects.
            var cover = reconnect && minShow > TimeSpan.Zero && GameSession.IsForeground(App.MainHwnd)
                ? App.MainHwnd : IntPtr.Zero;
            if (cover == IntPtr.Zero) await WaitForTransition();
            if (canPresent?.Invoke() == false) return null;
            bool raisedCover = cover != IntPtr.Zero && (GetWindowLong(cover, -20 /*GWL_EXSTYLE*/) & 0x8 /*WS_EX_TOPMOST*/) == 0;
            if (raisedCover) LaunchMonitor.SetTopmost(cover, true);
            try
            {
                long focusAttempt = GameSession.IsForeground(hwnd) ? thawStarted : Stopwatch.GetTimestamp();
                if (!await FocusGame(hwnd) || canPresent?.Invoke() == false)
                {
                    DebugLogger.Log($"[QuickResume] could not focus {entry.Name}; session retained");
                    return null;
                }

                long controllerStarted = controllerRecovery != null ? Stopwatch.GetTimestamp() : 0;
                GameControllerMapping.RefreshAfterResume();
                // Consume only the device work handled by this attempt. A later notification may queue another.
                missedDevices = _missedDevices.Remove(entry.Key, out reconnect) || missedDevices;
                bool sawArrival = _lastBuiltInArrival.Window == hwnd && _lastBuiltInArrival.At >= focusAttempt;
                if (reconnect && sawArrival)
                    DebugLogger.Log($"[QuickResume] {entry.Name} had focus when the controller came back");
                else if (reconnect && (!entry.EnhancedSleep || Gamepad.Gamepads.Any(IsBuiltIn)))
                    await ReconnectController(entry);
                else if (missedDevices || entry.EnhancedSleep)
                    NudgeDevices(entry);

                controllerRecovery?.Invoke((long)Stopwatch.GetElapsedTime(controllerStarted).TotalMilliseconds);
                if (cover != IntPtr.Zero) await WaitForTransition();
                if (canPresent?.Invoke() == false || !GameSession.IsForeground(hwnd)) return null;
                if (entry.Paused)
                {
                    bool unpaused = await Task.Run(() =>
                    {
                        if (canPresent?.Invoke() == false || !GameSession.IsForeground(hwnd)) return false;
                        GameSession.TapKey(GameSession.VkEscape);
                        return true;
                    });
                    if (!unpaused) return null;
                }
            }
            finally { if (raisedCover) LaunchMonitor.SetTopmost(cover, false); }

            _missedDevices.Remove(entry.Key);
            SettingsStore.Data.Suspended.Remove(entry);
            SettingsStore.SaveQuickResume();
            Changed?.Invoke();
            DebugLogger.Log($"[QuickResume] restored {entry.Name} in {sw.ElapsedMilliseconds} ms; window 0x{hwnd.ToInt64():X}");
            return sw.ElapsedMilliseconds;

            Task WaitForTransition()
            {
                var wait = minShow - sw.Elapsed;
                return wait > TimeSpan.Zero ? Task.Delay(wait) : Task.CompletedTask;
            }
        }

        private static async Task<bool> FocusGame(IntPtr hwnd)
        {
            var focused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ForegroundMonitor.Changed += CheckFocus;
            try
            {
                LaunchMonitor.BringToFront(hwnd);
                if (GameSession.IsForeground(hwnd)) return true;
                await Task.WhenAny(focused.Task, Task.Delay(750));
                return GameSession.IsForeground(hwnd);
            }
            finally { ForegroundMonitor.Changed -= CheckFocus; }

            void CheckFocus()
            {
                if (GameSession.IsForeground(hwnd)) focused.TrySetResult();
            }
        }

        /// <summary>Unfreeze a suspended game and ask it to quit (it saves through its own exit).</summary>
        public static void CloseSuspended(SuspendedGame entry)
        {
            if (_resumingKey == entry.Key) return;
            if (!Unfreeze(entry)) { SettingsStore.SaveQuickResume(); return; }
            if (_missedDevices.Remove(entry.Key)) NudgeDevices(entry);
            SettingsStore.Data.Suspended.Remove(entry);
            SettingsStore.SaveQuickResume();
            var game = LibraryService.Games.FirstOrDefault(x => x.Key == entry.Key);
            if (game != null) GameSession.RequestClose(game);
            DebugLogger.Log($"[QuickResume] closing {entry.Name} to make room");
            Changed?.Invoke();
        }

        /// <summary>X: end a suspended game right away (no save). Its processes are killed while still frozen.</summary>
        public static void ForceCloseSuspended(SuspendedGame entry)
        {
            if (_resumingKey == entry.Key) return;
            for (int i = 0; i < entry.Pids.Count; i++)
            {
                if (!SameProcess(entry.Pids[i], entry.Starts.ElementAtOrDefault(i))) continue;
                try { using var p = System.Diagnostics.Process.GetProcessById(entry.Pids[i]); p.Kill(entireProcessTree: true); }
                catch { }
            }
            ReleaseSleepFreeze(entry);
            _missedDevices.Remove(entry.Key);
            SettingsStore.Data.Suspended.Remove(entry);
            SettingsStore.SaveQuickResume();
            DebugLogger.Log($"[QuickResume] force closed {entry.Name}");
            Changed?.Invoke();
        }

        private static bool Unfreeze(SuspendedGame entry)
        {
            if (entry.EnhancedSleep)
                return ReleaseSleepFreeze(entry) || entry.ResumedPids.Count != 0;

            return entry.TryResumeProcesses(SameProcess, ResumeProcess) && AnyAlive(entry);

            static bool ResumeProcess(int pid)
            {
                var h = OpenProcess(PROCESS_SUSPEND_RESUME, false, (uint)pid);
                if (h == IntPtr.Zero)
                {
                    DebugLogger.Log($"[QuickResume] cannot open process {pid} to resume (Win32 {Marshal.GetLastWin32Error()})");
                    return false;
                }
                try
                {
                    int status = NtResumeProcess(h);
                    if (status != 0) DebugLogger.Log($"[QuickResume] resume process {pid} failed (0x{status:X8})");
                    return status == 0;
                }
                finally { CloseHandle(h); }
            }
        }

        private static bool AnyAlive(SuspendedGame s) => s.Pids.Where((p, i) => SameProcess(p, s.Starts.ElementAtOrDefault(i))).Any();

        private static bool SameProcess(int pid, long startTicks)
        {
            long now = StartTicks(pid);
            if (now == 0) return false;                 // gone (or not readable at all)
            if (startTicks == 0) return true;           // recorded by an older build that couldn't read it
            return Math.Abs(now - startTicks) < TimeSpan.TicksPerSecond; // same process, not a reused id
        }

        /// <summary>
        /// When the process started (UTC ticks), read with the limited query right so it also works for Store
        /// games (Process.StartTime needs more access and failed for Forza, which made Scarlett think the
        /// still-frozen game was gone and suspend it a second time).
        /// </summary>
        /// <remarks>
        /// A process that has ended stays readable while anything still holds a handle to it (Scarlett, Gaming Services,
        /// Game Bar…), start time included, so an ended game read as still suspended. It counts as gone once it has an
        /// exit code.
        /// </remarks>
        private static long StartTicks(int pid)
        {
            var h = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, (uint)pid);
            if (h == IntPtr.Zero) return 0;
            try
            {
                if (GetExitCodeProcess(h, out uint code) && code != 259 /*STILL_ACTIVE*/)
                {
                    if (_loggedExits.Add(pid)) DebugLogger.Log($"[QuickResume] process {pid} has ended (exit code 0x{code:X8})");
                    return 0;
                }
                return GetProcessTimes(h, out var created, out _, out _, out _) ? DateTime.FromFileTimeUtc(created).Ticks : 0;
            }
            finally { CloseHandle(h); }
        }

        private static readonly HashSet<int> _loggedExits = new();

        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);

        private static string? KeepFrame(string key, byte[]? image)
        {
            if (image == null) return null;
            try
            {
                var dir = Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, "quickresume");
                Directory.CreateDirectory(dir);
                var name = string.Concat(key.Select(c => char.IsLetterOrDigit(c) ? c : '_')) + ".jpg";
                var dst = Path.Combine(dir, name);
                File.WriteAllBytes(dst, image);
                return dst;
            }
            catch { return null; }
        }

        /// <summary>A soft blur of the still for the hero background (shrink, then scale back up smoothly).</summary>
        private static string? BlurFrame(string sharp)
        {
            try
            {
                var dst = Path.ChangeExtension(sharp, null) + "-hero.jpg";
                using var src = new System.Drawing.Bitmap(sharp);
                using var small = new System.Drawing.Bitmap(160, 90);
                using (var g = System.Drawing.Graphics.FromImage(small)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.DrawImage(src, 0, 0, 160, 90); }
                using var big = new System.Drawing.Bitmap(1280, 720);
                using (var g = System.Drawing.Graphics.FromImage(big))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(small, new System.Drawing.Rectangle(-6, -6, 1292, 732));
                }
                big.Save(dst, System.Drawing.Imaging.ImageFormat.Jpeg);
                return dst;
            }
            catch { return null; }
        }

        private static long Commit(IntPtr h)
        {
            var c = new PROCESS_MEMORY_COUNTERS { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>() };
            return GetProcessMemoryInfo(h, ref c, c.cb) ? (long)c.PagefileUsage : 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        private static long WorkingSet(IntPtr h)
        {
            var c = new PROCESS_MEMORY_COUNTERS { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>() };
            return GetProcessMemoryInfo(h, ref c, c.cb) ? (long)c.WorkingSetSize : 0;
        }

        // ── Win32 ───────────────────────────────────────────────────────

        private const uint PROCESS_SUSPEND_RESUME = 0x0800, PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_SET_QUOTA = 0x0100;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_MEMORY_COUNTERS
        {
            public uint cb, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
        }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr h);
        [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")] private static extern bool EmptyWorkingSet(IntPtr h);
        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")] private static extern bool GetProcessMemoryInfo(IntPtr h, ref PROCESS_MEMORY_COUNTERS c, uint cb);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    }
}
