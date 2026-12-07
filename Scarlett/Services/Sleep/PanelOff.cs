using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Sleep
{
    /// <summary>What <see cref="PanelOff.RestoreLayout"/> found: nothing of Scarlett's to undo, the picture back and verified, or not verified.</summary>
    internal enum PanelRestore { NotNeeded, Restored, Failed }

    /// <summary>
    /// The built-in panel truly off while download mode is dark, without standby. Switching the monitor off on this
    /// Modern Standby device puts the system to sleep, but taking the panel out of the desktop doesn't: a virtual display
    /// (the IddCx driver Root\MttVDD, kept disabled so Windows normally sees no second display) is switched on by the
    /// scheduled task ScarlettVirtualDisplayOn, and the layout set to "second screen only"; the panel then powers off
    /// and the system stays awake with the network up. Leaving is always the other way round: layout back to "built-in
    /// only", verified, and only then the ScarlettVirtualDisplayOff task, because Windows vetoes disabling the display
    /// the desktop is on and the device then needs a reboot (the device is also marked disabled at next start, so a
    /// reboot always comes back on the panel). Machines without both tasks never get here: brightness 0 only.
    /// A marker file (<see cref="PowerButtonProtocol.PanelOffMarkerFileName"/>) is written before the first step and
    /// removed only once the virtual display is confirmed off; without it the layout is never touched, and with it the
    /// power button daemon puts the layout back by itself when Scarlett can't. Everything here blocks: worker threads
    /// only (SleepCoordinator's hardware chain). Experiment that proved it: scripts/experiments/panel-off-test.ps1.
    /// </summary>
    internal static class PanelOff
    {
        private const string OnTask = "ScarlettVirtualDisplayOn", OffTask = "ScarlettVirtualDisplayOff";
        private const string HardwareId = @"Root\MttVDD";

        private static readonly TimeSpan TaskLimit = TimeSpan.FromSeconds(5);
        /// <summary>The experiment saw the virtual monitor within a few seconds of the On task; 20 s is its limit too.</summary>
        private static readonly TimeSpan MonitorWait = TimeSpan.FromSeconds(20);
        /// <summary>Windows re-plans the layout when a monitor appears (sometimes picking "second screen only" itself).</summary>
        private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan LayoutWait = TimeSpan.FromSeconds(3), RestoreWait = TimeSpan.FromMilliseconds(2500);
        private static readonly TimeSpan OffWait = TimeSpan.FromSeconds(15), EarlierOffWait = TimeSpan.FromSeconds(25);
        /// <summary>
        /// How long the On task may still be at work after it was started (its script waits up to 10 s for the device).
        /// The Off task must not run meanwhile: it would find the device still off, do nothing, and the On script would
        /// then switch it on behind it.
        /// </summary>
        private static readonly TimeSpan OnTaskSettle = TimeSpan.FromSeconds(15);
        /// <summary>Screen on/off notices this soon after a switch may come from the switch itself (see SleepCoordinator.OnDisplay).</summary>
        private static readonly TimeSpan NoticeGrace = TimeSpan.FromSeconds(5);

        private static string? _folder;
        private static Task<bool>? _installed;
        private static readonly object Gate = new();
        // Turning the virtual display off runs after the picture is back, one attempt after another.
        private static Task _turningOff = Task.CompletedTask;
        private static int _switching;
        private static long _quietUntil, _onStartedTicks;

        /// <summary>At startup (any thread): where the marker lives, and whether the two tasks exist (checked in the background).</summary>
        public static void Init(string stateFolder)
        {
            if (_folder != null) return;
            _folder = stateFolder;
            _installed = Task.Run(() =>
            {
                bool found = TaskExists(OnTask) && TaskExists(OffTask);
                DebugLogger.Log(found ? $"[Sleep] panel: virtual display tasks found; download mode can switch the built-in panel off"
                                      : "[Sleep] panel: no virtual display tasks; download mode dims to brightness 0 only");
                return found;
            });
        }

        /// <summary>A display switch is under way or just ended: screen on/off notices may be the switch, not sleep and wake.</summary>
        public static bool IgnoringDisplayNotices =>
            Volatile.Read(ref _switching) > 0 || Stopwatch.GetTimestamp() < Interlocked.Read(ref _quietUntil);

        /// <summary>How much of the notice grace period is left (zero when none).</summary>
        public static TimeSpan QuietLeft
        {
            get
            {
                if (Volatile.Read(ref _switching) > 0) return NoticeGrace;
                long left = Interlocked.Read(ref _quietUntil) - Stopwatch.GetTimestamp();
                return left > 0 ? TimeSpan.FromSeconds((double)left / Stopwatch.Frequency) : TimeSpan.Zero;
            }
        }

        /// <summary>The attempts to turn the virtual display off that are still running (completed when none).</summary>
        public static Task TurningOff { get { lock (Gate) return _turningOff; } }

        /// <summary>No switch of Scarlett's is left, or the desktop is verified on the built-in panel only: safe to sleep.</summary>
        public static bool SafeToSleep() => !MarkerExists || DisplayLayout.Current() == PanelOffRules.BuiltInOnly;

        // ── Entering ──────────────────────────────────────────────────────

        /// <summary>
        /// Download mode went dark (brightness 0 is already done): switch the panel off if this machine is set up for it
        /// and nothing else is connected. Any failure is undone here; a cancel (download mode ending) just stops, and the
        /// leave that cancelled it puts everything back right after.
        /// </summary>
        public static void Enter(CancellationToken cancel)
        {
            var clock = Stopwatch.StartNew();
            if (!Installed()) return;
            if (!WaitForEarlierOff(cancel)) return;
            if (cancel.IsCancellationRequested) { DebugLogger.Log("[Sleep] panel: download mode ended before the switch began"); return; }
            // An earlier attempt that couldn't confirm the virtual display off (e.g. slept meanwhile): finish it first.
            if (MarkerExists) TurnVirtualOff("left from an earlier switch");

            uint layout = DisplayLayout.Current();
            var connected = DisplayLayout.Connected();
            var route = PanelOffRules.ShouldUse(true, MarkerExists, layout, connected);
            if (route != PanelRoute.Use)
            {
                DebugLogger.Log($"[Sleep] panel: not switching ({route}; layout {PanelOffRules.LayoutName(layout)}, displays {Describe(connected)}); brightness 0 only");
                return;
            }
            if (!WriteMarker()) return; // never change the layout without the marker

            bool off;
            using (Switching()) off = SwitchOff(cancel, clock);
            if (off)
            {
                DebugLogger.Log($"[Sleep] panel: built-in panel off after {clock.ElapsedMilliseconds} ms (desktop on the virtual display only)");
                return;
            }
            if (cancel.IsCancellationRequested)
            {
                DebugLogger.Log($"[Sleep] panel: switch abandoned after {clock.ElapsedMilliseconds} ms: download mode is ending (undone by the leave)");
                return;
            }
            DebugLogger.Log($"[Sleep] panel: switch failed after {clock.ElapsedMilliseconds} ms; undoing it and staying at brightness 0");
            RestoreLayout("the switch failed");
            StartTurningOff("the switch failed");
        }

        /// <summary>On task, wait for the virtual monitor, "second screen only", verify. False when any step failed or was cancelled.</summary>
        private static bool SwitchOff(CancellationToken cancel, Stopwatch clock)
        {
            Interlocked.Exchange(ref _onStartedTicks, Stopwatch.GetTimestamp());
            if (!RunTask(OnTask)) return false;
            var waited = Stopwatch.StartNew();
            while (DisplayLayout.Connected() is not { Other: > 0 })
            {
                if (waited.Elapsed > MonitorWait)
                {
                    DebugLogger.Log($"[Sleep] panel: the virtual monitor didn't appear within {MonitorWait.TotalSeconds:0} s");
                    return false;
                }
                if (cancel.WaitHandle.WaitOne(250)) return false;
            }
            DebugLogger.Log($"[Sleep] panel: virtual monitor appeared after {waited.ElapsedMilliseconds} ms (+{clock.ElapsedMilliseconds} ms)");
            if (cancel.WaitHandle.WaitOne(Settle)) return false;

            uint layout = DisplayLayout.Current();
            if (layout == PanelOffRules.SecondOnly)
                DebugLogger.Log("[Sleep] panel: Windows picked 'second screen only' by itself (its remembered layout)");
            else
            {
                var applied = Stopwatch.StartNew();
                int result = DisplayLayout.Apply(PanelOffRules.SecondOnly);
                DebugLogger.Log($"[Sleep] panel: layout was '{PanelOffRules.LayoutName(layout)}'; asked for 'second screen only': result {result} in {applied.ElapsedMilliseconds} ms");
                if (result != 0) return false;
            }
            if (WaitForLayout(l => l == PanelOffRules.SecondOnly, LayoutWait, cancel) is var now && now != PanelOffRules.SecondOnly)
            {
                if (!cancel.IsCancellationRequested) DebugLogger.Log($"[Sleep] panel: the layout didn't become 'second screen only' (it is '{PanelOffRules.LayoutName(now)}')");
                return false;
            }
            return true;
        }

        /// <summary>A switch from an earlier download mode may still be turning the virtual display off: wait for it, bounded.</summary>
        private static bool WaitForEarlierOff(CancellationToken cancel)
        {
            var pending = TurningOff;
            if (pending.IsCompleted) return true;
            DebugLogger.Log("[Sleep] panel: the virtual display from an earlier switch is still turning off; waiting");
            var waited = Stopwatch.StartNew();
            try
            {
                if (pending.Wait((int)EarlierOffWait.TotalMilliseconds, cancel)) return true;
                DebugLogger.Log($"[Sleep] panel: still turning off after {waited.ElapsedMilliseconds} ms; brightness 0 only this time");
            }
            catch (OperationCanceledException) { DebugLogger.Log("[Sleep] panel: download mode ended while waiting for the earlier switch"); }
            catch (AggregateException) { return true; } // that attempt failed; it logged why, and the marker check below decides
            return false;
        }

        // ── Leaving ───────────────────────────────────────────────────────

        /// <summary>
        /// Put the desktop back on the built-in panel, if Scarlett's marker says it was moved. Quick (about a second):
        /// the first step of every way out, before the controls and the brightness. Never touches the layout without
        /// the marker. Doesn't turn the virtual display off: <see cref="StartTurningOff"/> does, afterwards.
        /// </summary>
        public static PanelRestore RestoreLayout(string why)
        {
            try
            {
                if (!MarkerExists) return PanelRestore.NotNeeded;
                var clock = Stopwatch.StartNew();
                using var _ = Switching();
                int builtInTries = 0;
                bool triedExtend = false;
                while (true)
                {
                    uint layout = DisplayLayout.Current();
                    switch (PanelOffRules.NextLayoutStep(true, layout, builtInTries, triedExtend))
                    {
                        case PanelLayoutStep.NothingToDo:
                            return PanelRestore.NotNeeded;
                        case PanelLayoutStep.Verified:
                            DebugLogger.Log($"[Sleep] panel: desktop on the built-in panel only ({why}), verified after {clock.ElapsedMilliseconds} ms");
                            return PanelRestore.Restored;
                        case PanelLayoutStep.ApplyBuiltInOnly:
                        {
                            builtInTries++;
                            int result = DisplayLayout.Apply(PanelOffRules.BuiltInOnly);
                            uint now = WaitForLayout(l => l == PanelOffRules.BuiltInOnly, RestoreWait, CancellationToken.None);
                            DebugLogger.Log($"[Sleep] panel: layout was '{PanelOffRules.LayoutName(layout)}'; asked for 'built-in only' ({why}): result {result}, now '{PanelOffRules.LayoutName(now)}' (+{clock.ElapsedMilliseconds} ms)");
                            break;
                        }
                        case PanelLayoutStep.ApplyExtend:
                        {
                            triedExtend = true;
                            int result = DisplayLayout.Apply(PanelOffRules.Extend);
                            uint now = WaitForLayout(l => l is PanelOffRules.Extend or PanelOffRules.Duplicate or PanelOffRules.BuiltInOnly, RestoreWait, CancellationToken.None);
                            DebugLogger.Log($"[Sleep] panel: 'built-in only' didn't stick; asked for 'extend' so the panel shows: result {result}, now '{PanelOffRules.LayoutName(now)}'");
                            break;
                        }
                        default:
                            DebugLogger.Log($"[Sleep] panel: COULDN'T put the desktop on the built-in panel only (layout '{PanelOffRules.LayoutName(layout)}', {why}); the virtual display stays on and the marker stays for the next try (a reboot always restores the panel)");
                            return PanelRestore.Failed;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] panel: putting the desktop back failed: {ex.Message}");
                return PanelRestore.Failed;
            }
        }

        /// <summary>Turn the virtual display off in the background, after the attempts already queued. Does nothing without the marker.</summary>
        public static Task StartTurningOff(string why)
        {
            lock (Gate) return _turningOff = _turningOff.ContinueWith(_ => TurnVirtualOff(why), TaskScheduler.Default);
        }

        /// <summary>
        /// The slow last step: with the layout verified as built-in only, the Off task, then wait for the device to report
        /// disabled. The marker goes only once it is confirmed off (or never came on); otherwise it stays, and the next
        /// switch or Scarlett's next start tries again.
        /// </summary>
        private static void TurnVirtualOff(string why)
        {
            try
            {
                if (!MarkerExists) return;
                var clock = Stopwatch.StartNew();
                using var _ = Switching();
                WaitForOnTask();
                if (DisplayLayout.Current() != PanelOffRules.BuiltInOnly && VirtualState() != VirtualDisplayState.Off)
                    RestoreLayout(why + ", before turning the virtual display off");
                bool ran = false;
                while (true)
                {
                    uint layout = DisplayLayout.Current();
                    var state = VirtualState();
                    switch (PanelOffRules.NextOffStep(MarkerExists, layout, state, ran))
                    {
                        case PanelOffStep.NothingToDo:
                            return;
                        case PanelOffStep.RemoveMarker:
                            DeleteMarker();
                            DebugLogger.Log(ran
                                ? $"[Sleep] panel: virtual display off after {clock.ElapsedMilliseconds} ms ({why}); displays {Describe(DisplayLayout.Connected())}"
                                : $"[Sleep] panel: virtual display already off ({why}); marker removed");
                            return;
                        case PanelOffStep.RunOffTask:
                            ran = true;
                            if (!RunTask(OffTask)) break; // then KeepMarker below
                            var waited = Stopwatch.StartNew();
                            while (VirtualState() != VirtualDisplayState.Off && waited.Elapsed < OffWait) Thread.Sleep(300);
                            break;
                        default:
                            DebugLogger.Log($"[Sleep] panel: virtual display not confirmed off after {clock.ElapsedMilliseconds} ms (device {state}, layout '{PanelOffRules.LayoutName(layout)}', {why}); marker kept for the next try");
                            return;
                    }
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel: turning the virtual display off failed: {ex.Message}"); }
        }

        /// <summary>
        /// A switch-on abandoned early (the user left at once) may leave the On task still running: wait until the device
        /// is on (then give Windows a moment, as it may move the desktop to the new monitor by itself) or the task's time
        /// is up, so the Off task always comes after it. Bounded by <see cref="OnTaskSettle"/>.
        /// </summary>
        private static void WaitForOnTask()
        {
            long started = Interlocked.Read(ref _onStartedTicks);
            if (started == 0 || Stopwatch.GetElapsedTime(started) >= OnTaskSettle) return;
            DebugLogger.Log($"[Sleep] panel: the On task was started {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms ago; letting it finish before turning the display off");
            while (Stopwatch.GetElapsedTime(started) < OnTaskSettle)
            {
                if (VirtualState() == VirtualDisplayState.On)
                {
                    Thread.Sleep(Settle + Settle);
                    break;
                }
                Thread.Sleep(300);
            }
            DebugLogger.Log($"[Sleep] panel: device {VirtualState()}, layout '{PanelOffRules.LayoutName(DisplayLayout.Current())}' {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms after the On task");
        }

        // ── Pieces ────────────────────────────────────────────────────────

        private static bool Installed()
        {
            var check = _installed;
            if (check == null) return false;
            try { return check.Wait(TimeSpan.FromSeconds(10)) && check.Result; }
            catch { return false; }
        }

        private static string? MarkerPath => _folder == null ? null : Path.Combine(_folder, PowerButtonProtocol.PanelOffMarkerFileName);

        private static bool MarkerExists => MarkerPath is string path && File.Exists(path);

        private static bool WriteMarker()
        {
            try
            {
                File.WriteAllText(MarkerPath ?? throw new InvalidOperationException("no state folder"), DateTime.UtcNow.ToString("O"));
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] panel: marker not written, so not switching: {ex.Message}");
                return false;
            }
        }

        private static void DeleteMarker()
        {
            try { if (MarkerPath is string path) File.Delete(path); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel: marker not removed: {ex.Message}"); }
        }

        private static IDisposable Switching()
        {
            Interlocked.Increment(ref _switching);
            return new SwitchScope();
        }

        private sealed class SwitchScope : IDisposable
        {
            private int _done;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) == 1) return;
                Interlocked.Exchange(ref _quietUntil, Stopwatch.GetTimestamp() + (long)(NoticeGrace.TotalSeconds * Stopwatch.Frequency));
                Interlocked.Decrement(ref _switching);
            }
        }

        /// <summary>Polls the layout until it is what's wanted or the time is up; returns the last reading.</summary>
        private static uint WaitForLayout(Func<uint, bool> wanted, TimeSpan limit, CancellationToken cancel)
        {
            var waited = Stopwatch.StartNew();
            while (true)
            {
                uint now = DisplayLayout.Current();
                if (wanted(now) || waited.Elapsed >= limit) return now;
                if (cancel.WaitHandle.WaitOne(150)) return DisplayLayout.Current();
            }
        }

        private static string Describe((int BuiltIn, int Other)? connected) =>
            connected is { } c ? $"{c.BuiltIn} built-in + {c.Other} other" : "unreadable";

        /// <summary>schtasks /query: the task exists for this user. Bounded.</summary>
        private static bool TaskExists(string name) => Schtasks(out _, "/query", "/tn", name) == 0;

        /// <summary>schtasks /run: starts the task (elevated, in this desktop session) and returns at once. Bounded.</summary>
        private static bool RunTask(string name)
        {
            var clock = Stopwatch.StartNew();
            int code = Schtasks(out string output, "/run", "/tn", name);
            DebugLogger.Log($"[Sleep] panel: task {name}: exit {code} in {clock.ElapsedMilliseconds} ms{(code != 0 && output.Length > 0 ? " (" + output + ")" : "")}");
            return code == 0;
        }

        /// <summary>Runs schtasks.exe without a window. Its exit code, or -1 when it couldn't run or took too long.</summary>
        private static int Schtasks(out string output, params string[] args)
        {
            output = "";
            try
            {
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var process = Process.Start(start);
                if (process == null) return -1;
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(TaskLimit))
                {
                    try { process.Kill(); } catch { }
                    output = "timed out";
                    return -1;
                }
                output = string.Join(" ", (stderr.Result + " " + stdout.Result).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())).Trim();
                return process.ExitCode;
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }

        /// <summary>
        /// The virtual display device: off when disabled (problem 22) or when it has no device node at all (after a boot,
        /// with the "disabled at next start" flag, the root enumerator doesn't create one); on when present otherwise.
        /// </summary>
        private static VirtualDisplayState VirtualState()
        {
            var displayClass = new Guid("4D36E968-E325-11CE-BFC1-08002BE10318");
            IntPtr set = SetupDiGetClassDevsW(ref displayClass, null, IntPtr.Zero, 0x2 /*DIGCF_PRESENT*/);
            if (set == new IntPtr(-1)) return VirtualDisplayState.Unknown;
            try
            {
                var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                var buffer = new byte[4096];
                for (uint i = 0; ; i++)
                {
                    if (!SetupDiEnumDeviceInfo(set, i, ref data))
                        return Marshal.GetLastWin32Error() == 259 /*ERROR_NO_MORE_ITEMS*/ ? VirtualDisplayState.Off : VirtualDisplayState.Unknown;
                    if (!SetupDiGetDeviceRegistryPropertyW(set, ref data, 1 /*SPDRP_HARDWAREID*/, out _, buffer, (uint)buffer.Length, out uint needed)) continue;
                    var ids = Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(needed, (uint)buffer.Length)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    if (!ids.Any(id => id.Equals(HardwareId, StringComparison.OrdinalIgnoreCase))) continue;
                    if (CM_Get_DevNode_Status(out uint status, out uint problem, data.DevInst, 0) != 0) return VirtualDisplayState.Unknown;
                    return (status & 0x400 /*DN_HAS_PROBLEM*/) != 0 && problem == 22 /*CM_PROB_DISABLED*/ ? VirtualDisplayState.Off : VirtualDisplayState.On;
                }
            }
            catch { return VirtualDisplayState.Unknown; }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevsW(ref Guid cls, string? enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint property, out uint type, byte[] buffer, uint size, out uint needed);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("cfgmgr32.dll")] private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
    }
}
