using Scarlett.Services.Power;
using Scarlett.Services.Devices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The power button daemon: Scarlett.exe started with <see cref="PowerButtonProtocol.DaemonFlag"/>. A small, separate
    /// process so the power button keeps working when Scarlett is busy, hung, crashed or being restarted. It is
    /// deliberately dumb: it listens to the button (raw input), owns the power plans' button setting (and puts it back),
    /// tells Scarlett about presses over a pipe, and falls back to plain sleep when Scarlett doesn't answer. All policy
    /// lives in Scarlett. No XAML, no single-instance key, no WinRT except the notification when it gives up.
    /// The message loop never waits on the pipe: lines go out through <see cref="PowerButtonPipe.Post"/>, which only
    /// queues, and no lock is held around pipe I/O, so the 500 ms fallback fires even with a wedged pipe. A watchdog
    /// thread checks the loop's heartbeat; if the loop has really stopped, it restores the plans and exits with
    /// <see cref="PowerButtonProtocol.WatchdogExitCode"/>.
    /// One more duty, also dumb: while Scarlett's panel-off marker is there (download mode moved the desktop to a
    /// virtual display, see <c>PanelOff</c>), every time the daemon acts on its own (sleeping for an unanswered press,
    /// restarting a crashed Scarlett, exiting) it first puts the display layout back to "built-in only", so a hung or
    /// dead Scarlett never leaves the player in front of a panel that is off. Only SetDisplayConfig, on a worker thread
    /// and bounded; none of the panel's own scheduled tasks, and the marker stays for Scarlett's next start to finish the cleanup.
    /// Who owns the button is decided by <see cref="PowerButtonOwnership"/>: on an Xbox Ally the HID button is heard
    /// through raw input and the button is taken at once; on other models (the ROG Ally and Ally X, whose ACPI button raw
    /// input can't see) the daemon first listens, through raw input and the kernel's power events
    /// (<see cref="PowerButtonTrace"/>), and only takes the button once it has heard it. This class runs its commands.
    /// While the button is Scarlett's, a Windows task outside the package waits for this process to be gone and puts the
    /// plans back if it couldn't itself (<see cref="PowerButtonGuard"/>).
    /// </summary>
    internal static class PowerButtonDaemon
    {
        private const uint WmApp = 0x8000, WmHello = WmApp + 1, WmBye = WmApp + 2, WmScarlettExited = WmApp + 3, WmPing = WmApp + 4, WmTrace = WmApp + 5;
        private const nuint TimerAck = 1, TimerRestart = 2, TimerCrash = 3, TimerRecheck = 4, TimerHeartbeat = 5;
        private static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan CrashDelay = TimeSpan.FromMilliseconds(1500);
        /// <summary>How long a layout restore may hold up what comes after it (sleep, exit). SetDisplayConfig takes about a second.</summary>
        private static readonly TimeSpan PanelRestoreLimit = TimeSpan.FromSeconds(3);
        /// <summary>A press this soon after the device resumed is the press that woke it, not a request to sleep again.</summary>
        private const long WakePressGuardMs = 1500;
        private static readonly Guid ActivePowerScheme = new("31F9F286-5084-42FE-B720-2B0264993763");
        private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");

        private static PowerButtonProtocol.DaemonArgs _args = null!;
        private static PowerButtonPlans? _plans;
        private static IntPtr _hwnd;
        private static WndProc? _proc; // kept alive for the window class
        private static readonly PowerButtonTracker Tracker = new();
        private static readonly RestartBudget Budget = new();
        private static readonly Dictionary<IntPtr, Device> Devices = new();

        /// <summary>
        /// One connection from Scarlett. UpsSent numbers the presses sent (message loop only); LastAck is the highest
        /// press number Scarlett has acked (set on the pipe's reader).
        /// </summary>
        private sealed class Link
        {
            public PowerButtonPipe? Pipe;
            public int LastAck, UpsSent;
        }

        // The current connection, swapped by the pipe thread, read by the message loop. No lock: a reference read.
        private static volatile Link? _link;
        private static (Link Link, int Up)? _pendingAck; // message loop only
        private static LivenessWatch? _watchdog;

        private static Process? _scarlett;
        private static int _scarlettPid, _crashedPid;
        private static volatile bool _bye, _endingSession, _quitting;
        private static bool _restartPending;
        private static long _resumedAt = long.MinValue / 2;
        private static int _restored;

        // Who owns the button, and the trace (message loop only, except the inbox the trace's thread fills).
        private static PowerButtonOwnership _owner = null!;
        private static PowerButtonTrace? _trace;
        private static int _traceGeneration, _lastTraceError = -1;
        private static readonly ConcurrentQueue<(int Generation, PowerButtonTraceEvent? Event, int EndCode)> TraceInbox = new();
        private static PowerButtonDaemonState _writtenState = PowerButtonDaemonState.Unknown;
        private static IntPtr _displayNotification;

        public static bool IsDaemonLaunch(string[] args) => PowerButtonProtocol.IsDaemonLaunch(args);

        public static int Run(string[] args)
        {
            var parsed = PowerButtonProtocol.ParseArgs(args);
            if (parsed == null) return 2;
            _args = parsed;
            if (parsed.LogFile != null) PowerButtonLog.UseOwnFile(parsed.LogFile);

            using var running = new Mutex(initiallyOwned: true, PowerButtonProtocol.MutexName, out bool created);
            if (!created)
            {
                PowerButtonLog.Log("another daemon is already running; exiting");
                return 0;
            }

            var hibernate = new PlanMarkerFile(Path.Combine(parsed.StateFolder, HibernateTimeoutPlans.MarkerFileName));
            _plans = new PowerButtonPlans(new WindowsPowerPlans(), new PlanMarkerFile(Path.Combine(parsed.StateFolder, PowerButtonProtocol.MarkerFileName)),
                new PowerButtonGuard(parsed.Aumid, hibernate.Load));
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                PowerButtonLog.Log($"daemon crashed: {e.ExceptionObject}");
                RestoreOnce("the daemon crashed");
                try { _trace?.Stop(); } catch { }
            };

            int code = 0;
            try
            {
                PowerButtonLog.Log($"daemon {Environment.ProcessId} started for Scarlett {parsed.ParentPid}");
                _owner = CreateOwnership(parsed.StateFolder);
                if (!CreateWindow()) return code = 3;
                if (!RegisterRawInput()) return code = 3;
                var scheme = ActivePowerScheme;
                RegisterPowerSettingNotification(_hwnd, ref scheme, 0 /*DEVICE_NOTIFY_WINDOW_HANDLE*/);
                var display = ConsoleDisplayState;
                _displayNotification = RegisterPowerSettingNotification(_hwnd, ref display, 0 /*DEVICE_NOTIFY_WINDOW_HANDLE*/);
                RegisterSuspendResumeNotification(_hwnd, 0 /*DEVICE_NOTIFY_WINDOW_HANDLE*/);
                if (!Execute(_owner.Start(NowMs())))
                {
                    PowerButtonLog.Log("the active plan's power button couldn't be taken over; stopping");
                    return code = 3;
                }
                SetTimer(_hwnd, TimerRecheck, 60_000, IntPtr.Zero);
                StartWatchdog();
                Watch(parsed.ParentPid);
                new Thread(ServePipe) { IsBackground = true, Name = "Power button pipe" }.Start();

                while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref message);
                    DispatchMessage(ref message);
                }
            }
            catch (Exception ex)
            {
                PowerButtonLog.Log($"daemon stopped: {ex}");
                code = 1;
            }
            finally
            {
                _quitting = true;
                RestoreOnce("the daemon is stopping");
                StopTrace();
                PowerButtonLog.Log($"daemon exiting ({code})");
            }
            return code;
        }

        private static void RestoreOnce(string why)
        {
            if (Interlocked.Exchange(ref _restored, 1) == 1) return;
            try { _plans?.Restore(why); }
            catch (Exception ex) { PowerButtonLog.Log($"restore failed: {ex.Message}"); }
            // After the plans: the button matters most, and the watchdog gives this whole method 3 s.
            if (PanelMarkerPresent()) RestorePanelBounded(why);
        }

        // ── The built-in panel ────────────────────────────────────────────

        private static bool PanelMarkerPresent()
        {
            try { return _args != null && File.Exists(Path.Combine(_args.StateFolder, PowerButtonProtocol.PanelOffMarkerFileName)); }
            catch { return false; }
        }

        /// <summary>Layout back to built-in only, if Scarlett's marker is there and it isn't already. Any thread but the loop.</summary>
        private static void RestorePanelLayout(string why)
        {
            try
            {
                if (!PanelMarkerPresent()) return;
                uint layout = DisplayLayout.Current();
                if (layout == PanelOffRules.BuiltInOnly)
                {
                    PowerButtonLog.Log($"panel-off marker present, layout already built-in only ({why}); left for Scarlett");
                    return;
                }
                var clock = Stopwatch.StartNew();
                int result = DisplayLayout.Apply(PanelOffRules.BuiltInOnly);
                PowerButtonLog.Log($"{why}: Scarlett had the built-in panel off; layout '{PanelOffRules.LayoutName(layout)}' → built-in only: result {result} in {clock.ElapsedMilliseconds} ms, now '{PanelOffRules.LayoutName(DisplayLayout.Current())}' (marker left for Scarlett)");
            }
            catch (Exception ex) { PowerButtonLog.Log($"putting the built-in panel back failed: {ex.Message}"); }
        }

        /// <summary>The restore on a worker, waited for at most <see cref="PanelRestoreLimit"/>. For the way out only.</summary>
        private static void RestorePanelBounded(string why)
        {
            try { Task.Run(() => RestorePanelLayout(why)).Wait(PanelRestoreLimit); }
            catch (Exception ex) { PowerButtonLog.Log($"putting the built-in panel back failed: {ex.Message}"); }
        }

        /// <summary>The restore on its own thread, then <paramref name="then"/> (posted when it is done, or after the limit regardless). The loop never waits.</summary>
        private static void RestorePanelThen(string why, Action? then)
        {
            new Thread(() =>
            {
                RestorePanelBounded(why);
                then?.Invoke();
            }) { IsBackground = true, Name = "Power button panel restore" }.Start();
        }

        private static void Quit(string why)
        {
            PowerButtonLog.Log($"stopping: {why}");
            _quitting = true;
            RestoreOnce(why);
            PostQuitMessage(0);
        }

        /// <summary>Scarlett can't be kept running: give the button back to Windows, say so, and stop.</summary>
        private static void GiveUp(string why)
        {
            PowerButtonLog.Log($"giving up: {why}");
            _quitting = true;
            RestoreOnce(why);
            RestoreHibernateTimeout(why);
            PowerButtonNotice.ShowFeaturesOff(messageBoxFallback: true);
            PostQuitMessage(0);
        }

        /// <summary>
        /// The hibernate timeout (the Hibernate setting) belongs to a running Scarlett, which puts it back itself when
        /// it closes. Only when Scarlett is gone for good (it keeps crashing) does the daemon do it, so Windows isn't
        /// left hibernating on a timeout nobody is looking after.
        /// </summary>
        private static void RestoreHibernateTimeout(string why)
        {
            try
            {
                var plans = new HibernateTimeoutPlans(
                    new WindowsPowerPlans(HibernateTimeoutPlans.SleepSubgroup, HibernateTimeoutPlans.HibernateTimeout),
                    new PlanMarkerFile(Path.Combine(_args.StateFolder, HibernateTimeoutPlans.MarkerFileName)));
                if (plans.HasMarker) Task.Run(() => plans.Restore(why)).Wait(TimeSpan.FromSeconds(3));
            }
            catch (Exception ex) { PowerButtonLog.Log($"restoring the hibernate timeout failed: {ex.Message}"); }
        }

        // ── Window ────────────────────────────────────────────────────────

        private static bool CreateWindow()
        {
            _proc = OnMessage;
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = GetModuleHandle(null),
                lpszClassName = "ScarlettPowerButton",
            };
            RegisterClassEx(ref wc);
            // A hidden top-level window (not message-only): it gets power and session broadcasts, and DefWindowProc
            // turns the display off for it.
            _hwnd = CreateWindowEx(0x80 /*WS_EX_TOOLWINDOW*/, "ScarlettPowerButton", "Scarlett power button", 0x80000000 /*WS_POPUP*/,
                0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            if (_hwnd != IntPtr.Zero) return true;
            PowerButtonLog.Log($"window creation failed: {Marshal.GetLastWin32Error()}");
            return false;
        }

        private static IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                switch (message)
                {
                    case 0x00FF: // WM_INPUT
                        OnRawInput(lParam);
                        break; // DefWindowProc cleans up after WM_INPUT
                    case 0x0113: // WM_TIMER
                        OnTimer((nuint)(nint)wParam);
                        return IntPtr.Zero;
                    case 0x0218: // WM_POWERBROADCAST
                        // Another plan became active, or the device woke: make sure the button is still Scarlett's.
                        if (wParam == (IntPtr)0x0012 /*PBT_APMRESUMEAUTOMATIC*/ || wParam == (IntPtr)0x0007 /*PBT_APMRESUMESUSPEND*/)
                        {
                            _resumedAt = Environment.TickCount64;
                            _owner.Guard.OnResume(NowMs());
                        }
                        if (wParam == (IntPtr)0x8013 /*PBT_POWERSETTINGCHANGE*/ && lParam != IntPtr.Zero && Marshal.PtrToStructure<Guid>(lParam) == ConsoleDisplayState)
                            OnDisplayState(Marshal.ReadInt32(lParam, 20)); // POWERBROADCAST_SETTING: GUID, DWORD DataLength, Data
                        else if (wParam == (IntPtr)0x8013 /*PBT_POWERSETTINGCHANGE*/ || wParam == (IntPtr)0x0012 /*PBT_APMRESUMEAUTOMATIC*/) PlansChanged();
                        return (IntPtr)1;
                    case WmTrace:
                        OnTraceInbox();
                        return IntPtr.Zero;
                    case WmHello:
                        OnHello((int)wParam);
                        return IntPtr.Zero;
                    case WmPing:
                        // Answered from this loop on purpose: a pong tells Scarlett the loop that handles the button is alive.
                        _link?.Pipe?.Post(PowerButtonProtocol.Pong);
                        return IntPtr.Zero;
                    case WmBye:
                        Quit("Scarlett is closing");
                        return IntPtr.Zero;
                    case WmScarlettExited:
                        OnScarlettExited((int)wParam);
                        return IntPtr.Zero;
                    case 0x0011: // WM_QUERYENDSESSION: Scarlett may be closed by Windows any moment now; that isn't a crash
                        _endingSession = true;
                        return (IntPtr)1;
                    case 0x0016: // WM_ENDSESSION
                        if (wParam != IntPtr.Zero) Quit("Windows is shutting down or signing out");
                        else _endingSession = false;
                        return IntPtr.Zero;
                }
            }
            catch (Exception ex) { PowerButtonLog.Log($"message 0x{message:X4} failed: {ex}"); }
            return DefWindowProc(hwnd, message, wParam, lParam);
        }

        private static void OnTimer(nuint id)
        {
            if (id == TimerHeartbeat)
            {
                _watchdog?.Beat(Environment.TickCount64);
                if (ClawExModel.Current && !_quitting) Execute(_owner.CheckTrial(NowMs()));
                return; // repeating
            }
            KillTimer(_hwnd, id);
            if (id == TimerAck) CheckAck();
            else if (id == TimerCrash)
            {
                if (_bye || _endingSession || _quitting) return;
                if (GetSystemMetrics(0x2000 /*SM_SHUTTINGDOWN*/) != 0) { Quit("Windows is shutting down"); return; }
                RestartScarlett();
            }
            else if (id == TimerRestart)
            {
                if (!_restartPending || _quitting) return;
                PowerButtonLog.Log($"Scarlett didn't come back within {RestartWait.TotalSeconds:0} s");
                RestartScarlett();
            }
            else if (id == TimerRecheck)
            {
                if (_restored == 0 && !_quitting) Execute(_owner.Recheck());
                SetTimer(_hwnd, TimerRecheck, 60_000, IntPtr.Zero);
            }
        }

        private static void PlansChanged()
        {
            if (_restored != 0 || _quitting || _plans == null) return;
            Execute(_owner.PlansChanged());
        }

        // ── Who owns the button ───────────────────────────────────────────

        /// <summary>Milliseconds on the performance counter: the clock the trace's time stamps use.</summary>
        private static long NowMs() => QpcToMs(Stopwatch.GetTimestamp());

        private static long QpcToMs(long qpc) => (long)(qpc * 1000.0 / Stopwatch.Frequency);

        private static PowerButtonOwnership CreateOwnership(string stateFolder)
        {
            bool traceOverride = string.Equals(Environment.GetEnvironmentVariable(PowerButtonProtocol.SourceOverrideVariable)?.Trim(), "trace", StringComparison.OrdinalIgnoreCase);
            AllyModel? model = null;
            try { model = AllyModel.Current; }
            catch (Exception ex) { PowerButtonLog.Log($"model check failed: {ex.Message}"); }
            bool clawEx = ClawExModel.Current;
            bool trusted = !clawEx && PowerButtonOwnership.IsTrusted(model?.HasXboxButton, traceOverride);
            var saved = PowerButtonSource.None;
            try
            {
                string path = Path.Combine(stateFolder, PowerButtonProtocol.SourceFileNameFor(ClawExModel.Current));
                if (File.Exists(path)) saved = PowerButtonOwnership.ParseSource(File.ReadAllText(path));
            }
            catch (Exception ex) { PowerButtonLog.Log($"couldn't read the saved source: {ex.Message}"); }
            PowerButtonLog.Log($"model: {model?.Name ?? "not a known model"}{(model != null ? $" ({model.BoardPrefix})" : "")}; " +
                (trusted ? "its power button is a HID button raw input hears" : "its power button isn't known to reach raw input") +
                $"; saved source: {(saved == PowerButtonSource.None ? "none" : PowerButtonOwnership.SourceWord(saved))}");
            if (traceOverride)
                PowerButtonLog.Log($"developer override {PowerButtonProtocol.SourceOverrideVariable}=trace is active: treated as an untrusted model, raw input is ignored, the trace only");
            return new PowerButtonOwnership(trusted, traceOverride, saved, verifyTrace: clawEx);
        }

        /// <summary>
        /// Run the state machine's commands. False when taking the plans failed (at start that stops the daemon, as in
        /// 0.2.0; later it is only logged and retried by the recheck).
        /// </summary>
        private static bool Execute(IReadOnlyList<OwnershipAction> actions)
        {
            bool ok = true;
            foreach (var action in actions)
            {
                try
                {
                    switch (action.Command)
                    {
                        case OwnershipCommand.Log:
                            PowerButtonLog.Log(action.Text ?? "");
                            break;
                        case OwnershipCommand.TakePlans:
                            if (_quitting || _restored != 0 || _plans == null) break;
                            if (!_plans.Take())
                            {
                                PowerButtonLog.Log("the active plan's power button isn't Scarlett's");
                                ok = false;
                            }
                            break;
                        case OwnershipCommand.RestorePlans:
                            if (_plans?.HasMarker == true) _plans.Restore(action.Text ?? "giving the button back");
                            break;
                        case OwnershipCommand.StartTrace:
                            StartTrace();
                            break;
                        case OwnershipCommand.StopTrace:
                            StopTrace();
                            break;
                        case OwnershipCommand.SaveHeard:
                            SaveSource((PowerButtonSource)action.Value);
                            break;
                        case OwnershipCommand.ForwardDown:
                            PowerButtonLog.Log("pressed");
                            _link?.Pipe?.Post(PowerButtonProtocol.Down);
                            break;
                        case OwnershipCommand.ForwardRelease:
                            OnRelease(action.Value);
                            break;
                    }
                }
                catch (Exception ex) { PowerButtonLog.Log($"{action.Command} failed: {ex.Message}"); }
            }
            WriteState();
            _trace?.SetFastFlush(_owner.WantsFastFlush);
            return ok;
        }

        private static void StartTrace()
        {
            if (_trace != null || _quitting) return;
            var trace = new PowerButtonTrace(PowerButtonTrace.Default);
            int generation = ++_traceGeneration;
            trace.Received += e =>
            {
                if (e.Id is not (PowerButtonTrace.PressId or PowerButtonTrace.StandbyEnterId or PowerButtonTrace.StandbyExitId)) return;
                TraceInbox.Enqueue((generation, e, 0));
                PostMessage(_hwnd, WmTrace, IntPtr.Zero, IntPtr.Zero);
            };
            trace.Ended += (code, expected) =>
            {
                if (expected) return;
                TraceInbox.Enqueue((generation, null, code));
                PostMessage(_hwnd, WmTrace, IntPtr.Zero, IntPtr.Zero);
            };
            int error = trace.Start();
            if (error == 0)
            {
                _trace = trace;
                PowerButtonLog.Log($"trace started (session '{trace.SessionName}')");
                _lastTraceError = 0;
                Execute(_owner.TraceStarted(NowMs()));
                return;
            }
            // The recheck retries every minute: say so only when the answer changes.
            if (error != _lastTraceError)
                PowerButtonLog.Log($"the trace couldn't start: error {error}" + (error == PowerButtonTrace.ErrorAccessDenied
                    ? " (access denied: Kernel-Power events need Scarlett's one-time setup, and the player signed in again after it); retrying every minute quietly"
                    : "; retrying every minute quietly"));
            _lastTraceError = error;
            Execute(_owner.TraceFailed(error == PowerButtonTrace.ErrorAccessDenied));
        }

        private static void StopTrace()
        {
            var trace = _trace;
            _trace = null;
            _traceGeneration++; // whatever it still has queued is dropped
            if (trace == null) return;
            trace.Stop();
            PowerButtonLog.Log("trace stopped");
        }

        private static void OnTraceInbox()
        {
            while (TraceInbox.TryDequeue(out var item))
            {
                if (item.Generation != _traceGeneration || _quitting) continue;
                if (item.Event is not PowerButtonTraceEvent e)
                {
                    PowerButtonLog.Log($"the trace ended by itself ({item.EndCode})");
                    _trace = null;
                    _lastTraceError = -1;
                    Execute(_owner.TraceEnded());
                    continue;
                }
                long now = NowMs();
                if (e.Id == PowerButtonTrace.PressId)
                {
                    // A press refused because the screen is "off": make sure that isn't a missed screen-on notice.
                    if (_owner.Owner == PowerButtonSource.Trace && !_owner.Guard.DisplayOn) AskDisplayState();
                    Execute(_owner.TracePress(e.PowerAction, QpcToMs(e.TimestampQpc), now));
                }
                else Execute(_owner.TraceStandby(e.Id, e.Reason, now));
            }
        }

        private static void OnDisplayState(int value)
        {
            bool on = value != 0; // 0 off, 1 on, 2 dimmed
            if (on != _owner.Guard.DisplayOn) PowerButtonLog.Log($"screen {(on ? "on" : "off")}");
            _owner.Guard.OnDisplay(on, NowMs());
            _trace?.SetFastFlush(_owner.WantsFastFlush);
        }

        /// <summary>Registering again makes Windows send the screen's current state straight away.</summary>
        private static void AskDisplayState()
        {
            if (_displayNotification != IntPtr.Zero) UnregisterPowerSettingNotification(_displayNotification);
            var display = ConsoleDisplayState;
            _displayNotification = RegisterPowerSettingNotification(_hwnd, ref display, 0);
        }

        /// <summary>None forgets the saved source, so the next daemon listens first.</summary>
        private static void SaveSource(PowerButtonSource source)
        {
            try
            {
                if (source == PowerButtonSource.None) File.Delete(Path.Combine(_args.StateFolder, PowerButtonProtocol.SourceFileNameFor(ClawExModel.Current)));
                else WriteSmallFile(PowerButtonProtocol.SourceFileNameFor(ClawExModel.Current), PowerButtonOwnership.SourceWord(source));
            }
            catch (Exception ex) { PowerButtonLog.Log($"couldn't save the source: {ex.Message}"); }
        }

        private static void WriteState()
        {
            var state = _owner.State;
            if (state == _writtenState) return;
            _writtenState = state;
            PowerButtonLog.Log($"state: {PowerButtonOwnership.StateWord(state)}");
            try { WriteSmallFile(PowerButtonProtocol.StateFileName, PowerButtonOwnership.StateWord(state)); }
            catch (Exception ex) { PowerButtonLog.Log($"couldn't write the state: {ex.Message}"); }
        }

        private static void WriteSmallFile(string name, string text)
        {
            string path = Path.Combine(_args.StateFolder, name), temp = path + ".tmp";
            Directory.CreateDirectory(_args.StateFolder);
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }

        // ── The button ────────────────────────────────────────────────────

        private sealed class Device
        {
            public string Name = "?";
            public IntPtr Preparsed;
            public bool Logged;
        }

        private static bool RegisterRawInput()
        {
            var devices = new[]
            {
                new RAWINPUTDEVICE { UsagePage = PowerButtonReport.UsagePage, Usage = PowerButtonReport.CollectionUsage, Flags = 0x00000100 /*RIDEV_INPUTSINK*/, Target = _hwnd },
            };
            if (RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>())) return true;
            PowerButtonLog.Log($"raw input registration failed: {Marshal.GetLastWin32Error()}");
            return false;
        }

        private static void OnRawInput(IntPtr handle)
        {
            uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            uint size = 0;
            GetRawInputData(handle, 0x10000003 /*RID_INPUT*/, IntPtr.Zero, ref size, headerSize);
            if (size == 0) return;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(handle, 0x10000003, buffer, ref size, headerSize) != size) return;
                var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
                if (header.Type != 2 /*RIM_TYPEHID*/) return;
                int reportSize = Marshal.ReadInt32(buffer, (int)headerSize);
                int count = Marshal.ReadInt32(buffer, (int)headerSize + 4);
                if (reportSize <= 0 || count <= 0 || headerSize + 8 + (long)reportSize * count > size) return;
                var device = DeviceFor(header.Device);
                for (int i = 0; i < count; i++)
                {
                    var report = new byte[reportSize];
                    Marshal.Copy(buffer + (int)headerSize + 8 + i * reportSize, report, 0, reportSize);
                    OnReport(device, report);
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static Device DeviceFor(IntPtr handle)
        {
            if (Devices.TryGetValue(handle, out var known)) return known;
            var device = new Device();
            uint size = 0;
            if (GetRawInputDeviceInfo(handle, 0x20000007 /*RIDI_DEVICENAME*/, IntPtr.Zero, ref size) == 0 && size > 0)
            {
                var name = Marshal.AllocHGlobal((int)size * 2);
                try { if ((int)GetRawInputDeviceInfo(handle, 0x20000007, name, ref size) > 0) device.Name = Marshal.PtrToStringUni(name) ?? "?"; }
                finally { Marshal.FreeHGlobal(name); }
            }
            size = 0;
            if (GetRawInputDeviceInfo(handle, 0x20000005 /*RIDI_PREPARSEDDATA*/, IntPtr.Zero, ref size) == 0 && size > 0)
            {
                var data = Marshal.AllocHGlobal((int)size); // kept for the life of the process
                if ((int)GetRawInputDeviceInfo(handle, 0x20000005, data, ref size) > 0) device.Preparsed = data;
                else Marshal.FreeHGlobal(data);
            }
            Devices[handle] = device;
            return device;
        }

        private static void OnReport(Device device, byte[] report)
        {
            uint? status = null;
            var usages = new ushort[16];
            uint found = (uint)usages.Length;
            if (device.Preparsed != IntPtr.Zero)
                status = unchecked((uint)HidP_GetUsages(0 /*HidP_Input*/, PowerButtonReport.UsagePage, 0, usages, ref found, device.Preparsed, report, (uint)report.Length));
            var pressedUsages = status == PowerButtonReport.HidpSuccess ? usages.Take((int)Math.Min(found, (uint)usages.Length)).ToArray() : Array.Empty<ushort>();
            if (!device.Logged)
            {
                device.Logged = true;
                PowerButtonLog.Log($"first report from {device.Name}: {Convert.ToHexString(report)}, HidP 0x{status ?? 0:X8}, usages [{string.Join(",", pressedUsages.Select(u => u.ToString("X2")))}]");
            }
            if (PowerButtonReport.Decide(status, pressedUsages, report) is not bool pressed) return;
            var (edge, held) = Tracker.Update(pressed, Environment.TickCount64);
            if (edge == PowerButtonTracker.Edge.None) return;
            bool justResumed = Environment.TickCount64 - _resumedAt < WakePressGuardMs;
            var hidEdge = edge switch
            {
                PowerButtonTracker.Edge.Down => PowerButtonOwnership.HidEdge.Down,
                PowerButtonTracker.Edge.Up => PowerButtonOwnership.HidEdge.Up,
                _ => PowerButtonOwnership.HidEdge.LongHold,
            };
            Execute(_owner.Hid(hidEdge, held, justResumed, NowMs()));
        }

        /// <summary>Tell Scarlett. If it isn't there or doesn't answer in time, sleep the way Windows would have.</summary>
        private static void OnRelease(long held)
        {
            var link = _link;
            int press = link == null ? 0 : link.UpsSent + 1;
            if (link?.Pipe == null || !link.Pipe.Post(PowerButtonProtocol.Up(held, press)))
            {
                PowerButtonLog.Log($"released after {held} ms; Scarlett isn't connected, so sleeping");
                SleepNow();
                return;
            }
            link.UpsSent = press;
            _pendingAck = (link, press);
            PowerButtonLog.Log($"released after {held} ms (press {press})");
            SetTimer(_hwnd, TimerAck, (uint)PowerButtonProtocol.AckTimeout.TotalMilliseconds, IntPtr.Zero);
        }

        /// <summary>
        /// Only numbers, never the pipe: works the same when the pipe is wedged. The press counts as taken only when
        /// Scarlett's ack carries its number; an ack for an earlier press (one it skipped, or sent late) doesn't.
        /// </summary>
        private static void CheckAck()
        {
            var pending = _pendingAck;
            _pendingAck = null;
            int lastAck = pending is { } p ? Volatile.Read(ref p.Link.LastAck) : 0;
            if (pending?.Up is int up && lastAck == up) return;
            if (lastAck > 0) PowerButtonLog.Log($"Scarlett's last ack was for press {lastAck}, not press {pending?.Up}");
            PowerButtonLog.Log($"Scarlett didn't take the press within {PowerButtonProtocol.AckTimeout.TotalMilliseconds:0} ms; sleeping");
            SleepNow();
        }

        /// <summary>
        /// The way this device sleeps (PowerActions.Way): the display off on a Modern Standby device, which every handheld
        /// Scarlett knows is. Sent to the daemon's own window and handled by DefWindowProc: a broadcast could stall on
        /// frozen games' hung windows.
        /// </summary>
        private static void SleepNow()
        {
            // Never sleep onto the virtual display: the device would wake with the panel still off.
            if (PanelMarkerPresent()) RestorePanelThen("sleeping without Scarlett", PostSleep);
            else PostSleep();
        }

        private static async void PostSleep()
        {
            // Not awaited by anyone, so nothing may get out; SuspendAsync doesn't throw. Refused, the screen at least goes off.
            if (PowerActions.Way == SleepWay.Suspend && await PowerActions.SuspendAsync()) return;
            PostMessage(_hwnd, 0x0112 /*WM_SYSCOMMAND*/, (IntPtr)0xF170 /*SC_MONITORPOWER*/, (IntPtr)2);
        }

        // ── Scarlett ──────────────────────────────────────────────────────

        private static void ServePipe()
        {
            string name = PowerButtonProtocol.PipeName(Process.GetCurrentProcess().SessionId);
            while (!_quitting)
            {
                var link = new Link();
                try
                {
                    var server = PowerButtonPipe.CreateServer(name);
                    try { server.WaitForConnection(); }
                    catch { server.Dispose(); throw; }
                    link.Pipe = new PowerButtonPipe(server, line => OnLine(link, line));
                }
                catch (Exception ex)
                {
                    if (_quitting) return;
                    PowerButtonLog.Log($"pipe: {ex.Message}");
                    Thread.Sleep(250);
                    continue;
                }
                _link = link;
                link.Pipe.Post(PowerButtonProtocol.Ready(Environment.ProcessId));
                PowerButtonLog.Log("Scarlett connected");
                // Only this thread waits for the connection to end; nobody else ever waits on the pipe.
                string why = link.Pipe.Closed.GetAwaiter().GetResult();
                if (_link == link) _link = null;
                link.Pipe.Dispose();
                PowerButtonLog.Log($"Scarlett disconnected ({why})");
            }
        }

        /// <summary>On the pipe's reader. Anything for the loop is posted to it, never waited on.</summary>
        private static void OnLine(Link link, string line)
        {
            var message = PowerButtonProtocol.Parse(line);
            switch (message.Kind)
            {
                case PowerButtonProtocol.Kind.Hello:
                    PostMessage(_hwnd, WmHello, (IntPtr)message.Value, IntPtr.Zero);
                    break;
                case PowerButtonProtocol.Kind.Ack:
                    // Keep the highest number: a late ack for an earlier press can't undo a newer one.
                    for (int seen = Volatile.Read(ref link.LastAck); message.Press > seen;)
                    {
                        int was = Interlocked.CompareExchange(ref link.LastAck, message.Press, seen);
                        if (was == seen) break;
                        seen = was;
                    }
                    break;
                case PowerButtonProtocol.Kind.Ping:
                    PostMessage(_hwnd, WmPing, IntPtr.Zero, IntPtr.Zero);
                    break;
                case PowerButtonProtocol.Kind.Bye:
                    _bye = true;
                    PostMessage(_hwnd, WmBye, IntPtr.Zero, IntPtr.Zero);
                    break;
                default:
                    PowerButtonLog.Log($"unknown message: {line}");
                    break;
            }
        }

        // ── Watchdog ──────────────────────────────────────────────────────

        /// <summary>
        /// The loop stamps a heartbeat from a timer; a background thread checks it. If the loop has stopped (and the
        /// watchdog itself was demonstrably running meanwhile, so it isn't standby, see <see cref="LivenessWatch"/>),
        /// the button would be dead: put the plans back and exit with a code Scarlett recognises.
        /// </summary>
        private static void StartWatchdog()
        {
            var watch = _watchdog = new LivenessWatch(PowerButtonProtocol.WatchdogLimit, PowerButtonProtocol.HeartbeatInterval, Environment.TickCount64);
            SetTimer(_hwnd, TimerHeartbeat, (uint)PowerButtonProtocol.HeartbeatInterval.TotalMilliseconds, IntPtr.Zero);
            new Thread(() =>
            {
                while (!_quitting)
                {
                    Thread.Sleep(PowerButtonProtocol.HeartbeatInterval);
                    long now = Environment.TickCount64;
                    if (_quitting || !watch.Check(now)) continue;
                    PowerButtonLog.Log($"watchdog: the message loop hasn't run for {watch.SinceBeatMs(now)} ms; restoring the power button and exiting");
                    // The restore must not hang the exit either.
                    Task.Run(() => RestoreOnce("the daemon's message loop stopped")).Wait(TimeSpan.FromSeconds(3));
                    TerminateProcess(GetCurrentProcess(), PowerButtonProtocol.WatchdogExitCode);
                }
            }) { IsBackground = true, Name = "Power button watchdog" }.Start();
        }

        private static void OnHello(int pid)
        {
            if (_restartPending)
            {
                _restartPending = false;
                KillTimer(_hwnd, TimerRestart);
                PowerButtonLog.Log($"Scarlett is back ({pid})");
            }
            Watch(pid);
        }

        /// <summary>Notice when this Scarlett process ends. Never kills it: a hung Scarlett just doesn't ack.</summary>
        private static void Watch(int pid)
        {
            if (pid == _scarlettPid && _scarlett != null) return;
            _scarlett?.Dispose();
            _scarlett = null;
            _scarlettPid = pid;
            try
            {
                var process = Process.GetProcessById(pid);
                process.Exited += (_, _) => PostMessage(_hwnd, WmScarlettExited, (IntPtr)pid, IntPtr.Zero);
                process.EnableRaisingEvents = true; // raises Exited right away if it has already ended
                _scarlett = process;
            }
            catch (Exception)
            {
                PostMessage(_hwnd, WmScarlettExited, (IntPtr)pid, IntPtr.Zero);
            }
        }

        private static void OnScarlettExited(int pid)
        {
            if (pid != _scarlettPid) return; // an earlier instance
            _scarlett?.Dispose();
            _scarlett = null;
            if (_bye || _quitting) return;
            PowerButtonLog.Log($"Scarlett ({pid}) ended without saying bye");
            _crashedPid = pid;
            // Give a Windows shutdown, or a bye still on its way, a moment to show up first.
            SetTimer(_hwnd, TimerCrash, (uint)CrashDelay.TotalMilliseconds, IntPtr.Zero);
        }

        private static void RestartScarlett()
        {
            if (!Budget.TryConsume(DateTime.UtcNow))
            {
                _restartPending = false;
                GiveUp("Scarlett keeps closing");
                return;
            }
            WriteFrontFlag();
            if (PanelMarkerPresent()) RestorePanelThen("Scarlett stopped", null);
            PowerButtonLog.Log($"restarting Scarlett (attempt {Budget.Used(DateTime.UtcNow)} of {Budget.Attempts})");
            try
            {
                // Through app activation, like the Start menu: the package's identity and entry point, not the exe path.
                using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + _args.Aumid) { UseShellExecute = false });
            }
            catch (Exception ex) { PowerButtonLog.Log($"couldn't start Scarlett: {ex.Message}"); }
            _restartPending = true;
            SetTimer(_hwnd, TimerRestart, (uint)RestartWait.TotalMilliseconds, IntPtr.Zero);
        }

        /// <summary>The window in front (a game) for the restarted Scarlett to put back in front once it is up.</summary>
        private static void WriteFrontFlag()
        {
            try
            {
                var front = GetForegroundWindow();
                if (front == IntPtr.Zero) return;
                GetWindowThreadProcessId(front, out uint pid);
                if (pid == (uint)_crashedPid || pid == (uint)Environment.ProcessId) return;
                // With Scarlett gone, a game frozen by Quick Resume (or the ghost Windows shows for it) ends up in
                // front. That isn't what the player was looking at: Scarlett was.
                if (IsHungAppWindow(front)) return;
                File.WriteAllText(Path.Combine(_args.StateFolder, PowerButtonProtocol.FrontFlagFileName), front.ToInt64().ToString());
            }
            catch (Exception ex) { PowerButtonLog.Log($"couldn't note the window in front: {ex.Message}"); }
        }

        // ── Win32 ─────────────────────────────────────────────────────────

        private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize, style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTHEADER { public uint Type, Size; public IntPtr Device, WParam; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, int exitCode);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetMessage(out MSG message, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG message);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DispatchMessage(ref MSG message);
        [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern nuint SetTimer(IntPtr hwnd, nuint id, uint ms, IntPtr callback);
        [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hwnd, nuint id);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
        [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
        [DllImport("user32.dll")] private static extern IntPtr RegisterSuspendResumeNotification(IntPtr recipient, int flags);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
        [DllImport("hid.dll")] private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection, [In, Out] ushort[] usages, ref uint usageLength, IntPtr preparsed, byte[] report, uint reportLength);
    }
}
