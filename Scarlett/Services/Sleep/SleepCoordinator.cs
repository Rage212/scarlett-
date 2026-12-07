using Microsoft.UI.Dispatching;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services.Downloads;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using State = Scarlett.Services.Sleep.SleepFlowState;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// What a power button press (or Scarlett's own Sleep) does with Enhanced sleep on. Either "Going to sleep": a short
    /// animation, running games frozen, sleep, and on wake the game that was in front comes back by itself. Or, while
    /// downloads are running, download mode: the download screen for a few seconds, then the screen and the controls go
    /// "off" with the device at its lowest power limit, kept awake until the queue is done, then real sleep.
    /// Real sleep is standby; with the Hibernate setting Windows hibernates the device out of it (<see cref="Hibernation"/>).
    /// During the download screen a power press pauses the downloads and sleeps right away, and B cancels; while dark,
    /// a power press is the way back. "Off" is brightness 0 (<see cref="ScreenPower"/>) and, where a virtual display is
    /// set up, the built-in panel really powered off (<see cref="PanelOff"/>). Press decisions:
    /// <see cref="SleepModeDecision"/>. Runs on the UI thread.
    /// </summary>
    internal static partial class SleepCoordinator
    {
        /// <summary>Where the flow is. Anything but Idle means Scarlett ignores controller and Ally-button input.</summary>
        public static State Current { get; private set; }
        public static bool Active => Current != State.Idle;

        /// <summary>How long each way of asking for sleep gets to turn the screen off.</summary>
        private static readonly TimeSpan ScreenOffTimeout = TimeSpan.FromMilliseconds(2500);
        /// <summary>A press this soon after waking is the wake press itself, not a request to sleep again.</summary>
        private static readonly TimeSpan WakePressGuard = TimeSpan.FromMilliseconds(1500);
        private static readonly TimeSpan QueueRecheck = TimeSpan.FromSeconds(10);
        /// <summary>How long the hibernate plan may hold the sleep up (it writes the power plans, normally in milliseconds).</summary>
        private static readonly TimeSpan HibernatePlanWait = TimeSpan.FromSeconds(2);
        /// <summary>
        /// While asleep: Scarlett standing still for <see cref="StoodStill"/> between two looks at the clock means
        /// the device slept and is running again; the screen-on notice then gets <see cref="WakeNoticeGrace"/> to
        /// arrive before Scarlett asks for the screen's state itself.
        /// </summary>
        private static readonly TimeSpan WakeLook = TimeSpan.FromSeconds(1), StoodStill = TimeSpan.FromSeconds(5), WakeNoticeGrace = TimeSpan.FromSeconds(2);

        private static DispatcherQueue? _ui;
        private static GameSurfaceWindow? _surface;
        private static SleepScreen? _screen;
        private static CancellationTokenSource? _cancel, _sleepNow;
        // Downloads this flow paused before sleeping, resumed on wake.
        private static readonly List<DownloadJob> _pausedDownloads = new();
        private static bool _queueHeld;
        private static TaskCompletionSource? _screenOff, _screenOn, _queueChanged;
        private static bool _sawScreenOff, _darkScreenWentOff;
        // Stopwatch timestamps. The screen-off one is written on the notification's own thread: Windows freezes
        // Scarlett within milliseconds of the screen going off, often before the UI thread has seen the notice.
        private static long _screenOffTicks, _wokeTicks;
        private static Stopwatch? _flowClock;
        private static TimeSpan _screenOffAt;

        // Power saving while download mode is dark. Left through LeavePowerSaving only.
        private static bool _powerSaving, _wattsOverridden;
        private static StayAwakeRequest? _stayAwake;
        // Screen, panel and controls are switched on worker threads (WMI, the display configuration, the controller
        // chip), one after another in order. A slow panel switch-on is cancelled through this, so leaving never waits
        // behind it; the leave queued right after it then undoes whatever it got to.
        private static Task _hardwareWork = Task.CompletedTask;
        private static CancellationTokenSource? _panelCancel;
        /// <summary>How long leaving may take before Scarlett asks Windows to sleep: picture back, then the virtual display off.</summary>
        private static readonly TimeSpan LeaveBeforeSleep = TimeSpan.FromSeconds(10), VirtualOffBeforeSleep = TimeSpan.FromSeconds(25);
        private static IntPtr _surfaceOver;

        public static void Init(DispatcherQueue ui)
        {
            if (_ui != null) return;
            _ui = ui;
            PowerButtonService.Pressed += OnPowerButton;
            PowerButtonService.Down += () => _screen?.SetPowerButtonPressed(true);
            DownloadManager.Changed += OnDownloadsChanged;
            try { PanelOff.Init(Windows.Storage.ApplicationData.Current.LocalFolder.Path); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel: not available: {ex.Message}"); }
            // Undo a dark download mode left behind by a crash (each does nothing if it wasn't left off): the picture on
            // the built-in panel first, then the controls and the brightness, then the virtual display off.
            _hardwareWork = Task.Run(() =>
            {
                var panel = PanelRestore.NotNeeded;
                Safely("putting the desktop back on the built-in panel", () => panel = PanelOff.RestoreLayout("left behind by an earlier run"));
                Safely("turning the screen on", ScreenPower.TurnOn);
                Safely("turning the controls on", () => ControlsPower.TurnOn(ui));
                if (panel == PanelRestore.NotNeeded) return;
                ui.TryEnqueue(RefitWindowsSoon);
                PanelOff.StartTurningOff("left behind by an earlier run");
            });
            StartDevPreviewIfAsked();
        }

        /// <summary>Scarlett's own Sleep (System panel, Command Center). False when Enhanced sleep is off: sleep as before.</summary>
        public static bool Request()
        {
            if (!PowerButtonService.Enabled || _ui == null) return false;
            _ui.TryEnqueue(() =>
            {
                if (Current == State.Idle && !_previewing) Begin("sleep from Scarlett");
            });
            return true;
        }

        /// <summary>The screen turned on or off (OverlayService's power notifications, any thread).</summary>
        public static void OnDisplay(bool on)
        {
            // Read here, on the notice's own thread: by the time the UI thread sees it, the switch may be over.
            bool duringSwitch = PanelOff.IgnoringDisplayNotices;
            if (!on) Interlocked.Exchange(ref _screenOffTicks, Stopwatch.GetTimestamp());
            _ui?.TryEnqueue(() =>
            {
                // A display coming back can leave Scarlett's window out of full screen (MainWindow.KeepFullScreen waits
                // for a switch in progress by itself).
                if (on) App.CheckMainWindowFullScreen("the screen turned on");
                if (Current == State.DownloadDark)
                {
                    // Moving the desktop to the virtual display and back can come with notices of its own; they say
                    // nothing about sleep. A real sleep and wake while dark comes well after a switch (and the power
                    // button still leaves download mode either way).
                    if (duringSwitch)
                    {
                        DebugLogger.Log($"[Sleep] panel: screen {(on ? "on" : "off")} notice during a display switch; ignored");
                        return;
                    }
                    // The screen is held on while dark, so off and on again means the device slept after all (Windows
                    // took a press because the daemon was gone). Whoever woke it must not be left behind a black
                    // screen with the controls off: leave download mode.
                    if (!on) _darkScreenWentOff = true;
                    else if (_darkScreenWentOff)
                    {
                        DebugLogger.Log("[Sleep] the device slept and woke while download mode was dark: leaving download mode");
                        _wokeTicks = Stopwatch.GetTimestamp();
                        _cancel?.Cancel();
                    }
                    return;
                }
                if (Current != State.Asleep) return;
                if (!on)
                {
                    _sawScreenOff = true;
                    _screenOff?.TrySetResult();
                }
                else if (_sawScreenOff) _screenOn?.TrySetResult();
            });
        }

        /// <summary>Scarlett is closing: never leave the screen dark or the power limit held down.</summary>
        public static void ShutDown()
        {
            _cancel?.Cancel();
            _ = LeavePowerSaving();
            ResumePausedDownloads();
            try { _hardwareWork.Wait(TimeSpan.FromSeconds(4)); } catch { }
            // Long enough to get the Off task started; it finishes on its own after Scarlett is gone, and anything left
            // over is finished at the next start (the marker stays until the virtual display is confirmed off).
            try { PanelOff.TurningOff.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }

        private static void OnPowerButton(long holdMs)
        {
            _screen?.SetPowerButtonPressed(false);
            if (_previewing) return;
            bool justWoke = _wokeTicks != 0 && Stopwatch.GetElapsedTime(_wokeTicks) < WakePressGuard;
            switch (SleepModeDecision.ForPowerButton(Current, holdMs, justWoke, _sawScreenOff))
            {
                case SleepPressAction.Start:
                    Begin("power button");
                    break;
                case SleepPressAction.PauseDownloadsAndSleep:
                    DebugLogger.Log("[Sleep] power button during the download screen: pausing downloads and sleeping now");
                    _sleepNow?.Cancel();
                    break;
                case SleepPressAction.LeaveDownloadMode:
                    DebugLogger.Log("[Sleep] power button: leaving download mode");
                    _cancel?.Cancel();
                    break;
                case SleepPressAction.Wake:
                    // We only run again after waking, so the screen-on notice was missed: don't stay stuck behind a black screen.
                    DebugLogger.Log("[Sleep] power button while asleep: no screen-on notice came; waking up");
                    _screenOn?.TrySetResult();
                    break;
                default:
                    DebugLogger.Log(justWoke && Current == State.Idle
                        ? "[Sleep] power button ignored: the device has only just woken"
                        : $"[Sleep] power button ignored ({Current})");
                    break;
            }
        }

        /// <summary>Controller input while the flow runs (ShellPage.OnPad): B cancels the download screen, nothing else does anything.</summary>
        public static void OnPadButton(PadButton button)
        {
            if (_previewing || !SleepModeDecision.PadCancelsDownloadMode(Current, button == PadButton.B)) return;
            DebugLogger.Log("[Sleep] B: leaving download mode");
            _cancel?.Cancel();
        }

        private static IReadOnlyList<DownloadJob> ActiveJobs() => DownloadManager.ActiveJobs.ToList();

        private static bool DownloadsWorking() => SleepModeDecision.IsDownloadMode(DownloadManager.Jobs.Select(job => job.State.ToString()));

        private static async void Begin(string why)
        {
            if (Current != State.Idle) return;
            // Download mode as the setting has it at this press (Only on charger: plugged in now). Without it, working
            // downloads are paused for the sleep as when download mode is skipped with a second press, and resumed on wake.
            var jobStates = DownloadManager.Jobs.Select(job => job.State.ToString()).ToList();
            bool download = SleepModeDecision.IsDownloadMode(jobStates, SettingsStore.Data.DownloadMode, PowerService.Source == PowerSource.Plugged);
            bool pauseDownloads = !download && SleepModeDecision.IsDownloadMode(jobStates);
            var frontWindow = LaunchMonitor.Foreground;
            var frontGame = PowerService.GameForForegroundProcess(GameSession.ForegroundProcessId);
            var cancel = _cancel = new CancellationTokenSource();
            var sleepNow = _sleepNow = new CancellationTokenSource();
            var clock = _flowClock = Stopwatch.StartNew();
            // The Hibernate setting plans this sleep now, while the animation runs: the battery as it is, the timeout
            // into the plans. Download mode can be hours long, so there it is planned when the sleep itself comes.
            var hibernate = download ? null : Hibernation.PrepareAsync();
            Current = download ? State.DownloadIntro : State.SleepAnimating;
            DebugLogger.Log($"[Sleep] {why}: {(download ? "download mode" : pauseDownloads ? "going to sleep, downloads paused (no download mode)" : "going to sleep")}, in front: {frontGame?.Name ?? "no game"}");

            SleepScreen screen;
            try { screen = Show(frontGame != null ? frontWindow : App.MainHwnd); }
            catch (Exception ex)
            {
                // Without the screen, at least sleep: the press was already taken from the daemon.
                DebugLogger.Log($"[Sleep] couldn't show the sleep screen: {ex}");
                Finish();
                _ = Task.Run(PowerActions.LegacySleep);
                return;
            }

            string? resumeKey = null;
            try
            {
                try
                {
                    if (download)
                    {
                        Safely("measuring the download speed", DarkPowerTracker.MarkBeforeDark);
                        screen.ShowDownloadMode(ActiveJobs());
                    }
                    else
                    {
                        if (pauseDownloads) PauseDownloadsForSleep();
                        screen.ShowGoingToSleep(downloadsPaused: pauseDownloads);
                    }
                    resumeKey = await FreezeGamesAsync(frontGame);
                    if (download && await DownloadModeAsync(screen, clock, cancel.Token, sleepNow.Token))
                    {
                        // Power press during the download screen: pause the downloads and sleep like the sleep path.
                        Current = State.SleepAnimating;
                        PauseDownloadsForSleep();
                        screen.ShowGoingToSleep(downloadsPaused: true);
                        await Task.Delay(SleepScreen.SleepTime);
                    }
                    else if (!download && SleepScreen.SleepTime - clock.Elapsed is var left && left > TimeSpan.Zero) await Task.Delay(left);
                    Current = State.Asleep;
                    await HibernatePlannedAsync(hibernate ?? Hibernation.PrepareAsync());
                    await SleepUntilWakeAsync();
                }
                catch (OperationCanceledException) { DebugLogger.Log("[Sleep] download mode cancelled"); }
                finally
                {
                    _ = LeavePowerSaving();
                    // Awake again, or never asleep: the sleep's own hibernate timeout must not stay in the plans.
                    Hibernation.OnWake();
                }
                ResumePausedDownloads();
                Current = State.Waking;
                await screen.FadeOutAsync();
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] sleep flow failed: {ex}"); }
            finally { Finish(); }

            if (resumeKey == null) return;
            try { await QuickResume.ResumeAsync(resumeKey); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] resuming after sleep failed: {ex.Message}"); }

            void Finish()
            {
                _ = LeavePowerSaving();
                ResumePausedDownloads();
                try { _surface?.Hide(); if (_surface != null) _surface.Content = null; }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] hiding the sleep screen failed: {ex.Message}"); }
                _screen = null;
                _cancel = null;
                _sleepNow = null;
                cancel.Dispose();
                sleepNow.Dispose();
                _screenOff = _screenOn = _queueChanged = null;
                _sawScreenOff = _darkScreenWentOff = false;
                _flowClock = null;
                Current = State.Idle;
                // Checks of Scarlett's window are held while dark or asleep: look now that the flow is over.
                App.CheckMainWindowFullScreen("the sleep flow ended");
            }
        }

        /// <summary>A fresh screen in the reused surface, over the game in front or over Scarlett, covering the display.</summary>
        private static SleepScreen Show(IntPtr over)
        {
            _surface ??= new GameSurfaceWindow();
            var screen = new SleepScreen();
            _screen = screen;
            _surface.Content = screen;
            _surfaceOver = over != IntPtr.Zero ? over : App.MainHwnd;
            _surface.ShowOver(_surfaceOver);
            return screen;
        }

        /// <summary>
        /// With Quick Resume's auto-suspend on, freeze every running game (kept in RAM: see QuickResume.FreezeForSleep).
        /// Returns the key of the game that was in front if it was frozen, to resume it on wake.
        /// </summary>
        private static async Task<string?> FreezeGamesAsync(Game? front)
        {
            if (!SettingsStore.Data.AutoSuspendOnSwitch) return null;
            string? frozenFront = null;
            foreach (var game in PowerService.RunningGames())
            {
                if (game.IsApp || QuickResume.IsSuspended(game.Key)) continue;
                bool inFront = game.Key == front?.Key;
                var error = QuickResume.FreezeForSleep(game, inFront);
                await Task.Yield();
                if (error != null) DebugLogger.Log($"[Sleep] {game.Name} not frozen: {error}");
                else if (inFront) frozenFront = game.Key;
            }
            return frozenFront;
        }

        /// <summary>
        /// The download screen and its countdown, then dark power saving until the queue is done. Returns true when a
        /// power press during the download screen asked to pause and sleep now; throws OperationCanceledException when
        /// download mode was left (B, or a press while dark).
        /// </summary>
        private static async Task<bool> DownloadModeAsync(SleepScreen screen, Stopwatch clock, CancellationToken cancel, CancellationToken sleepNow)
        {
            using var screenUp = CancellationTokenSource.CreateLinkedTokenSource(cancel, sleepNow);
            try
            {
                _screenOffAt = SleepScreen.DownloadIntroTime + SleepScreen.DownloadScreenTime;
                while (true)
                {
                    screenUp.Token.ThrowIfCancellationRequested();
                    var left = _screenOffAt - clock.Elapsed;
                    if (left <= TimeSpan.Zero) break;
                    if (clock.Elapsed >= SleepScreen.DownloadIntroTime) Current = State.DownloadCountdown;
                    screen.UpdateDownloads(ActiveJobs(), left);
                    // Land on whole seconds of the countdown.
                    var step = TimeSpan.FromTicks(left.Ticks % TimeSpan.TicksPerSecond);
                    await Task.Delay(step > TimeSpan.FromMilliseconds(50) ? step : TimeSpan.FromSeconds(1), screenUp.Token);
                }
                Current = State.DownloadCountdown;
                screen.UpdateDownloads(ActiveJobs(), TimeSpan.Zero);
                screen.GoDark();
                await Task.Delay(SleepScreen.DarkTime, screenUp.Token);
            }
            catch (OperationCanceledException) when (sleepNow.IsCancellationRequested && !cancel.IsCancellationRequested)
            {
                return true;
            }

            Current = State.DownloadDark;
            if (DownloadsWorking()) EnterPowerSaving();
            while (DownloadsWorking())
            {
                var changed = _queueChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using (cancel.Register(() => changed.TrySetResult()))
                    await Task.WhenAny(changed.Task, Task.Delay(QueueRecheck));
                cancel.ThrowIfCancellationRequested();
            }
            DebugLogger.Log("[Sleep] downloads finished: going to sleep");
            await LeaveBeforeSleepAsync(cancel);
            return false;
        }

        /// <summary>
        /// Leave power saving and wait (bounded) until the desktop is back on the built-in panel and the virtual display
        /// is off, so the device never sleeps and wakes onto a display that isn't there. Without a panel switch this
        /// returns as soon as the screen and controls are back, as before. Throws OperationCanceledException (no sleep)
        /// when the panel isn't verified back.
        /// </summary>
        private static async Task LeaveBeforeSleepAsync(CancellationToken cancel)
        {
            var leave = LeavePowerSaving();
            if (await Task.WhenAny(leave, Task.Delay(LeaveBeforeSleep, cancel)) != leave && !cancel.IsCancellationRequested)
                DebugLogger.Log($"[Sleep] leaving power saving took over {LeaveBeforeSleep.TotalSeconds:0} s");
            cancel.ThrowIfCancellationRequested();
            var off = PanelOff.TurningOff;
            if (!off.IsCompleted)
            {
                DebugLogger.Log("[Sleep] panel: waiting for the virtual display to turn off before sleeping");
                if (await Task.WhenAny(off, Task.Delay(VirtualOffBeforeSleep, cancel)) != off && !cancel.IsCancellationRequested)
                    DebugLogger.Log($"[Sleep] panel: the virtual display isn't confirmed off after {VirtualOffBeforeSleep.TotalSeconds:0} s");
            }
            // Notices from the switch must not be taken for this sleep's own screen-off and screen-on.
            cancel.ThrowIfCancellationRequested();
            if (PanelOff.QuietLeft is var quiet && quiet > TimeSpan.Zero) await Task.Delay(quiet, cancel);
            if (!await Task.Run(PanelOff.SafeToSleep))
            {
                DebugLogger.Log("[Sleep] panel: the desktop isn't verified back on the built-in panel; not sleeping");
                throw new OperationCanceledException();
            }
        }

        /// <summary>Hold the queue and pause every download that can be paused; the ones paused here are resumed on wake.</summary>
        private static void PauseDownloadsForSleep()
        {
            DownloadManager.HoldQueue(true);
            _queueHeld = true;
            foreach (var job in DownloadManager.ActiveJobs.ToList())
            {
                if (!job.CanPause || job.State is not (DownloadState.Downloading or DownloadState.Starting)) continue;
                DownloadManager.Pause(job);
                if (job.State == DownloadState.Paused) _pausedDownloads.Add(job);
            }
            DebugLogger.Log($"[Sleep] paused {_pausedDownloads.Count} download(s) for sleep");
        }

        /// <summary>Resume exactly the downloads this flow paused, and let the queue move again. Safe to call any number of times.</summary>
        private static void ResumePausedDownloads()
        {
            if (_pausedDownloads.Count > 0) DebugLogger.Log($"[Sleep] resuming {_pausedDownloads.Count} download(s)");
            foreach (var job in _pausedDownloads)
            {
                try { if (job.State == DownloadState.Paused) DownloadManager.Resume(job); }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] resuming {job.Title} failed: {ex.Message}"); }
            }
            _pausedDownloads.Clear();
            if (_queueHeld)
            {
                _queueHeld = false;
                DownloadManager.HoldQueue(false);
            }
        }

        private static void OnDownloadsChanged()
        {
            if (_screen == null || _previewing) return;
            if (Current is State.DownloadIntro or State.DownloadCountdown && _flowClock != null)
            {
                var left = _screenOffAt - _flowClock.Elapsed;
                _screen.UpdateDownloads(ActiveJobs(), left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
            else if (Current == State.DownloadDark) _queueChanged?.TrySetResult();
        }

        /// <summary>
        /// Give the Hibernate setting's plan for this sleep a moment to reach the power plans: Windows counts the
        /// hibernate timeout from them once the device is in standby, when Scarlett no longer runs.
        /// </summary>
        private static async Task HibernatePlannedAsync(Task<HibernatePlan?> planned)
        {
            try
            {
                if (await Task.WhenAny(planned, Task.Delay(HibernatePlanWait)) != planned)
                    DebugLogger.Log("[Sleep] hibernate: the plan isn't ready; sleeping without waiting for it");
                else await planned;
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] hibernate: planning failed: {ex.Message}"); }
        }

        /// <summary>Ask Windows to sleep and wait for the screen to come back on. Gives up if the screen never turns off.</summary>
        private static async Task SleepUntilWakeAsync()
        {
            _sawScreenOff = false;
            var off = _screenOff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var on = _screenOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            long asked = Stopwatch.GetTimestamp();

            // First through Scarlett's own window: a frozen game can't answer a broadcast (see PowerActions.SleepFrom).
            if (!PowerActions.SleepFrom(App.MainHwnd) || !await ScreenWentOffAsync())
            {
                // Then the way Scarlett's Sleep has always worked. Off the UI thread: the broadcast can stall.
                DebugLogger.Log("[Sleep] the screen didn't turn off; asking every window");
                _ = Task.Run(PowerActions.Sleep);
                if (!await ScreenWentOffAsync())
                {
                    DebugLogger.Log("[Sleep] the screen still didn't turn off; giving up");
                    return;
                }
            }
            _sawScreenOff = true;
            await ScreenBackOnAsync(on.Task);
            _wokeTicks = Stopwatch.GetTimestamp();
            DebugLogger.Log("[Sleep] woke up");
            App.CheckMainWindowFullScreen("the device woke up");

            // The UI thread may only hear of the screen going off after waking, so the notice's own timestamp counts too.
            async Task<bool> ScreenWentOffAsync() =>
                await Task.WhenAny(off.Task, Task.Delay(ScreenOffTimeout)) == off.Task || Interlocked.Read(ref _screenOffTicks) > asked;
        }

        /// <summary>
        /// Wait for the screen-on notice. The device may come back from a hibernate (the Hibernate setting), and
        /// whether that notice always follows one isn't known, so the wall clock is watched as well: Scarlett doesn't
        /// run while the device sleeps, and a jump between two looks at the clock means it is running again. If the
        /// notice doesn't follow, Windows is asked for the screen's state, and "on" arrives like the notice would
        /// have. Standby lets Scarlett run for a moment now and then; the answer is "off" then and nothing happens.
        /// </summary>
        private static async Task ScreenBackOnAsync(Task on)
        {
            var last = DateTime.UtcNow;
            while (await Task.WhenAny(on, Task.Delay(WakeLook)) != on)
            {
                var now = DateTime.UtcNow;
                bool stoodStill = now - last >= StoodStill;
                last = now;
                if (!stoodStill) continue;
                if (await Task.WhenAny(on, Task.Delay(WakeNoticeGrace)) == on) return;
                DebugLogger.Log("[Sleep] running again and no screen-on notice yet; asking for the screen's state");
                OverlayService.AskDisplayState();
                last = DateTime.UtcNow;
            }
        }

        // ── Power saving while dark ───────────────────────────────────────

        private static void EnterPowerSaving()
        {
            if (_powerSaving) return;
            _powerSaving = true;
            DebugLogger.Log("[Sleep] download mode: screen and controls off, lowest power limit");
            _stayAwake = StayAwakeRequest.Create("Scarlett is finishing downloads with the screen off");
            var panelCancel = _panelCancel = new CancellationTokenSource();
            // Before the limit drops: the tracker takes the speed before dark at the normal limit.
            if (_ui != null && !_previewing) Safely("starting the power tracker", () => DarkPowerTracker.Start(_ui));
            if (PowerService.Supported && PowerService.ScarlettControl)
            {
                PowerService.SetOverrideWatts(DarkWatts());
                _wattsOverridden = true;
            }
            else DebugLogger.Log("[Sleep] the power limit can't be changed here (Scarlett isn't controlling power); leaving it");
            _hardwareWork = _hardwareWork.ContinueWith(_ =>
            {
                Safely("turning the screen off", ScreenPower.TurnOff);
                // The stick lights go dark with the screen, while the controller still listens (only lights Scarlett set).
                Safely("turning the lights off", () => AllyLighting.SetDark(true));
                Safely("turning the controls off", ControlsPower.TurnOff);
                // Brightness 0 is already there: the panel switch only goes further, and falls back to it.
                Safely("turning the panel off", () => PanelOff.Enter(panelCancel.Token));
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// The limit while dark: <see cref="DarkLimit.Default"/> (or the dev-dark-watts file's value) where the backend
        /// may go below <see cref="PowerService.MinWatts"/>, else <see cref="PowerService.MinWatts"/>. The file is read
        /// each time (a few bytes in LocalState) and left in place.
        /// </summary>
        private static int DarkWatts()
        {
            if (PowerService.Backend?.LowerDarkLimit != true)
            {
                DebugLogger.Log($"[Sleep] power: {PowerService.MinWatts} W, the lowest limit on this device");
                return PowerService.MinWatts;
            }
            string? text = null, error = null;
            try
            {
                var file = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, DarkLimit.FileName);
                if (File.Exists(file)) text = File.ReadAllText(file);
            }
            catch (Exception ex) { error = ex.Message; }
            var (watts, log) = DarkLimit.Choose(text, error);
            DebugLogger.Log($"[Sleep] power: {log}");
            return watts;
        }

        /// <summary>
        /// The one way out of power saving. Safe to call any number of times, from every exit. Returns the hardware work
        /// that puts things back: the desktop on the built-in panel first, then the controls and the brightness, then
        /// (in the background, see <see cref="PanelOff.TurningOff"/>) the virtual display off.
        /// </summary>
        private static Task LeavePowerSaving()
        {
            if (!_powerSaving) return _hardwareWork;
            _powerSaving = false;
            DebugLogger.Log("[Sleep] leaving download mode's power saving");
            // Before the override goes, so the summary names the limit that was in force.
            Safely("stopping the power tracker", DarkPowerTracker.Stop);
            if (_wattsOverridden)
            {
                _wattsOverridden = false;
                try { PowerService.SetOverrideWatts(null); }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] clearing the power limit override failed: {ex.Message}"); }
            }
            // A panel switch-on still under way stops now instead of holding up the way back.
            var panelCancel = _panelCancel;
            _panelCancel = null;
            try { panelCancel?.Cancel(); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel: cancelling the switch failed: {ex.Message}"); }
            // Kept until the picture is back: the system must not idle into standby with the panel out of the desktop.
            var stayAwake = _stayAwake;
            _stayAwake = null;
            var ui = _ui;
            return _hardwareWork = _hardwareWork.ContinueWith(_ =>
            {
                var panel = PanelRestore.NotNeeded;
                Safely("putting the desktop back on the built-in panel", () => panel = PanelOff.RestoreLayout("leaving download mode"));
                Safely("turning the controls on", () => ControlsPower.TurnOn(ui));
                Safely("turning the lights on", () => AllyLighting.SetDark(false));
                Safely("turning the screen on", ScreenPower.TurnOn);
                Safely("releasing the power request", () => stayAwake?.Dispose());
                panelCancel?.Dispose();
                if (panel == PanelRestore.NotNeeded) return;
                ui?.TryEnqueue(RefitWindowsSoon);
                PanelOff.StartTurningOff("leaving download mode");
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// After the desktop came back from the virtual display: Windows moves the windows back a moment later, sometimes
        /// at the virtual display's size or out of full screen. Fit Scarlett's window and the sleep screen to the panel
        /// again, and look at Scarlett's window once more a few seconds later: Windows keeps moving windows around for a
        /// couple of seconds after a layout change. UI thread.
        /// </summary>
        private static async void RefitWindowsSoon()
        {
            try
            {
                await Task.Delay(1500);
                App.RefitMainWindow();
                if (_screen != null && _surface != null)
                {
                    DebugLogger.Log("[Sleep] panel: fitting the sleep screen to the built-in panel again");
                    _surface.ShowOver(_surfaceOver);
                }
                await Task.Delay(4000);
                App.RefitMainWindow();
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel: refitting the windows failed: {ex.Message}"); }
        }

        private static void Safely(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] {what} failed: {ex.Message}"); }
        }
    }
}
