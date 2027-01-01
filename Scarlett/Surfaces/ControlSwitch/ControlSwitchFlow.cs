using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The control switch: who controls the device's power and buttons, Scarlett or a control app (Armoury Crate, Legion
    /// Space, G-Helper), handed over in one admin prompt behind the progress window (<see cref="ControlSwitchSurface"/>);
    /// and the prompts that start a switch: the checks when Scarlett comes to the front (other control apps running again
    /// beside Scarlett, G-Helper's Auto controller mode, a switch that didn't finish) and handing power back on a
    /// living-room PC. ≡ Options' power limits and Settings → Performance start it too, and Settings → Performance words
    /// its notes with the text helpers here. The prompts are panels on the shell's panel stack, reached through
    /// <see cref="IShellHost"/>.
    /// </summary>
    internal sealed class ControlSwitchFlow
    {
        private readonly IShellHost _host;

        /// <summary>Settings, built again after a switch while it is open.</summary>
        private readonly SettingsSurface _settings;

        /// <summary>The progress window's layer on the surface stack.</summary>
        private readonly ControlSwitchSurface _controlSwitch;

        /// <summary>Scarlett's menu: the checks wait while it is open, and it gets the focus back from the progress window.</summary>
        private readonly GameMenuSurface _gameMenu;

        /// <summary>The game page: the checks wait while it is open.</summary>
        private readonly GamePageSurface _gamePage;

        /// <summary>The welcome tour: the checks wait while it runs.</summary>
        private readonly WelcomeTourSurface _tour;

        /// <summary>The UI thread, where the progress window follows the steps and the living-room hand-back waits.</summary>
        private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

        public ControlSwitchFlow(IShellHost host, SettingsSurface settings, ControlSwitchSurface controlSwitch, GameMenuSurface gameMenu,
            GamePageSurface gamePage, WelcomeTourSurface tour)
        {
            _host = host;
            _settings = settings;
            _controlSwitch = controlSwitch;
            _gameMenu = gameMenu;
            _gamePage = gamePage;
            _tour = tour;
            _host.Lifetime.On(() => ForegroundMonitor.Changed += OnForegroundChanged, () => ForegroundMonitor.Changed -= OnForegroundChanged,
                "ForegroundMonitor.Changed (Armoury Crate opened)");
        }

        /// <summary>A control switch is running or its window is up: Settings is built again when it ends.</summary>
        internal bool Running => _controlSwitch.Window != null || _switchingControl;

        private bool _switchingControl;

        /// <summary>Living-room PCs leave power to Windows: give an Ally's power control back to Armoury Crate.</summary>
        internal void HandPowerBackForLivingRoom()
        {
            if (DeviceProfile.IsLivingRoom && PowerService.ScarlettControl) TogglePowerControl();
        }

        private DispatcherQueueTimer? _powerHandBack;

        /// <summary>
        /// Wait until the device profile stops changing before handing power back, so stepping past
        /// Living-room PC in the profile list doesn't raise an admin prompt.
        /// </summary>
        internal void ScheduleLivingRoomPowerHandBack()
        {
            if (_powerHandBack == null)
            {
                _powerHandBack = _dispatcher.CreateTimer();
                var timer = _powerHandBack;
                _host.Lifetime.Defer(timer.Stop, "the power hand-back timer");
                _powerHandBack.Interval = TimeSpan.FromSeconds(1.5);
                _powerHandBack.IsRepeating = false;
                _powerHandBack.Tick += (_, _) => HandPowerBackForLivingRoom();
            }
            _powerHandBack.Stop();
            if (DeviceProfile.IsLivingRoom && PowerService.ScarlettControl) _powerHandBack.Start();
        }

        /// <summary>Between Scarlett and the software that has the device, or had it last.</summary>
        internal void TogglePowerControl() => SwitchControl(PowerService.ScarlettControl ? PowerService.HandBackTarget : null);

        // async void: anything that escaped would end the app, and a switch that fails half way must not.
        /// <summary>
        /// Hand the device to Scarlett (null) or to one of the control apps (a <see cref="ControlSoftware"/> id), in one
        /// admin prompt however many apps it turns off or on, with a window showing each step.
        /// </summary>
        internal async void SwitchControl(string? target)
        {
            if (_switchingControl || ThemePreview.Holds(PreviewGate.ControlSwitch)) return;
            _switchingControl = true;
            // Quick access is a window of its own over a game: the progress window would be behind the game, in Scarlett's.
            bool overGame = _gameMenu.QuickOpen;
            try
            {
                bool toScarlett = target == null;
                DebugLogger.Log($"[Power] {target ?? "Scarlett"} chosen to control performance{(toScarlett && PowerService.HelperNeedsRenewal ? ": its helper is an older one and gets renewed" : "")}{(overGame ? " (from Quick access)" : "")}");
                if (toScarlett && !PowerService.Supported)
                {
                    _host.ShowToast(DeviceProfile.IsLivingRoom ? L10n.Get("LivingRoomPowerManagedByWindows")
                        : PowerService.UnavailableReason ?? L10n.Get("PowerUnavailableNotAnAlly"));
                    return;
                }
                // An app Scarlett can't switch off itself (Handheld Companion) has to be closed first.
                if (await PowerService.SwitchBlockedByAsync(target) is { } blocking)
                {
                    DebugLogger.Log($"[Power] not switching: {blocking} has to be closed first");
                    _host.ShowToast(L10n.Format("CloseAppToSwitchDeviceControl", blocking));
                    return;
                }
                string name = target == null ? "Scarlett" : ControlAppName(target);
                // The app already in control, chosen again: that turns off the apps running beside it. Scarlett chosen again:
                // that registers the task an older version didn't (MakerReturn).
                bool again = target != null ? !PowerService.ScarlettControl && PowerService.ControlOwner.Id == target
                    : PowerService.ScarlettControl && MakerReturn.TaskMissing;
                var plan = await PowerService.PlanSwitchAsync(target, again: again);
                await RunSwitchAsync(name,
                    target == null ? L10n.Get("ScarlettNowControlsPerformance") : L10n.Format("App0ControlsPerformance", name),
                    plan, progress => PowerService.SwitchControlAsync(target, progress, again), overGame);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] switching control failed: {ex.GetType().Name} {ex.Message}");
                _host.ShowToast(L10n.Get("NotChangedAdminPromptDeclined"));
            }
            finally { _switchingControl = false; }
            RefreshPowerViews();
        }

        /// <summary>The app the close question offers to turn back on, or null (<see cref="ControlSoftware.BackOnClose"/>).</summary>
        internal static ControlAppState? BackOnClose =>
            ControlSoftware.BackOnClose(PowerService.ScarlettControl, PowerService.Supported, PowerService.ControlChoices, PowerService.HandBackTarget);

        /// <summary>What stands under "Close Scarlett?", in the menu and in Settings (<see cref="DesktopQuestions.Close"/>).</summary>
        /// <param name="app"><see cref="BackOnClose"/>: it stays off when Scarlett closes, which the text then says.</param>
        internal static string CloseText(ControlAppState? app) =>
            string.Join(" ", DesktopQuestions.Close(QuickResume.HasSuspendedGames, appStaysOff: app != null)
                .Select(key => app is { } off ? PowerService.Oem(L10n.Get(key), off.Name) : L10n.Get(key)));

        /// <summary>"Close and turn Armoury Crate back on".</summary>
        internal static string CloseAndTurnOnText(ControlAppState app) => PowerService.Oem(L10n.Get("CloseAndTurnArmouryCrateBackOn"), app.Name);

        // async void: see SwitchControl.
        /// <summary>
        /// "Close and turn Armoury Crate back on": the normal switch (one admin prompt), then <paramref name="close"/>. With the
        /// prompt declined, or the switch failed, Scarlett stays open and in control and a notification says so. Notifications
        /// say how it goes, not the progress window: in desktop mode Scarlett's window is hidden.
        /// </summary>
        internal async void GiveBackAndClose(Action close)
        {
            if (_switchingControl || ThemePreview.Holds(PreviewGate.LeaveScarlett) || ThemePreview.Holds(PreviewGate.ControlSwitch)) return;
            _switchingControl = true;
            bool given = false;
            try
            {
                string target = PowerService.HandBackTarget, name = ControlAppName(target);
                DebugLogger.Log($"[Power] closing Scarlett: {target} chosen to get the device back first");
                if (await PowerService.SwitchBlockedByAsync(target) is { } blocking)
                {
                    DebugLogger.Log($"[Power] not switching: {blocking} has to be closed first");
                    _host.ShowToast(L10n.Format("CloseAppToSwitchDeviceControl", blocking));
                    return;
                }
                var plan = await PowerService.PlanSwitchAsync(target);
                await RunSwitchAsync(name, L10n.Format("App0ControlsPerformance", name), plan,
                    progress => PowerService.SwitchControlAsync(target, progress), overGame: true);
                given = !PowerService.ScarlettControl;
                if (!given && plan.Count == 0) _host.ShowToast(NotChanged(), NoticeKind.Error); // with a plan RunSwitchAsync said so
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] giving the device back before closing failed: {ex.GetType().Name} {ex.Message}");
                _host.ShowToast(L10n.Get("NotChangedAdminPromptDeclined"), NoticeKind.Error);
            }
            finally { _switchingControl = false; }
            if (!given)
            {
                DebugLogger.Log("[Power] Scarlett stays open: the device wasn't given back");
                RefreshPowerViews();
                return;
            }
            SettingsStore.Data.ControlGivenBackOnClose = true;
            SettingsStore.Save();
            close();
        }

        /// <summary>
        /// Run one switch: with nothing planned (it would change nothing) just the service call; otherwise behind the
        /// progress window, which follows the steps as the service reports them. Returns once the window has closed.
        /// </summary>
        /// <param name="name">Where the device goes, for the title ("Switching to G-Helper").</param>
        /// <param name="success">The result line on success.</param>
        /// <param name="overGame">Notifications say how it goes, not the progress window: nobody would see that.</param>
        private async Task RunSwitchAsync(string name, string success, IReadOnlyList<ControlSwitchStep> plan,
            Func<IProgress<ControlSwitchStep>?, Task<bool>> run, bool overGame = false)
        {
            bool boostWaited = PowerService.BoostWaitsForHelper;
            if (plan.Count == 0)
            {
                bool done = await run(null);
                DebugLogger.Log($"[Power] switch to {name} with nothing to do: {(done ? "ok" : "failed")}");
                return;
            }
            if (overGame)
            {
                _host.ShowToast(L10n.Get("WaitingForWindowsApproval"), NoticeKind.Working);
                ArmouryCrateServices.StartBlocked = false;
                bool switched;
                try { switched = await run(null); }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Power] switch to {name} failed: {ex.GetType().Name} {ex.Message}");
                    switched = false;
                }
                if (!switched) _host.ShowToast(NotChanged(), NoticeKind.Error);
                else if (!SayLimitsBoost(boostWaited)) _host.ShowToast(success);
                return;
            }
            var steps = plan.ToList();
            var window = new ControlSwitchWindow(L10n.Format("SwitchingTo0", name), steps.Select(SwitchStepLine).ToList(),
                L10n.Get("SwitchStepSlowHelp"), slowFrom: steps.IndexOf(ControlSwitchStep.Approve) + 1);
            var closed = new TaskCompletionSource();
            window.Closed += () =>
            {
                _controlSwitch.Closed(window);
                if (_host.TopPanel == null && _gameMenu.IsOpen) _gameMenu.Overlay.Focus(FocusState.Programmatic);
                else _host.FocusShell();
                closed.TrySetResult();
            };
            _controlSwitch.Show(window);

            // Created here, on the UI thread, so the reports arrive here; each one is a step starting.
            var progress = new Progress<ControlSwitchStep>(step =>
            {
                int index = steps.IndexOf(step);
                if (_dispatcher.HasThreadAccess) window.SetCurrent(index);
                else _dispatcher.TryEnqueue(() => window.SetCurrent(index));
            });
            bool ok;
            ArmouryCrateServices.StartBlocked = false;
            try { ok = await run(progress); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] switch to {name} failed: {ex.GetType().Name} {ex.Message}");
                ok = false;
            }
            if (ok) window.Succeed(success);
            else window.Fail(NotChanged());
            await closed.Task;
            if (ok) SayLimitsBoost(boostWaited);
        }

        /// <summary>
        /// Boosting waited for the helper this switch renewed: say that power limits boost from now on. False when nothing was
        /// said, since it didn't wait or still can't.
        /// </summary>
        private bool SayLimitsBoost(bool waited)
        {
            if (!waited || !PowerService.CanBoost) return false;
            _host.ShowToast(L10n.Get("LimitsBoostNow"));
            return true;
        }

        /// <summary>Why a switch changed nothing: the admin script was blocked, or its prompt was declined or failed.</summary>
        private static string NotChanged() =>
            PowerService.Backend is ClawExPower && ClawExBridge.LastFailure is { } failure
                ? "MSI Claw: " + failure
                : L10n.Get(ArmouryCrateServices.StartBlocked ? "NotChangedBlockedBySecurity" : "NotChangedAdminPromptDeclined");

        /// <summary>A step's line in the progress window, and the help shown under the list while it runs.</summary>
        private static (string Label, string? Help) SwitchStepLine(ControlSwitchStep step) => step switch
        {
            // Windows' prompt names Windows PowerShell (it runs the handoff), not Scarlett: say so, so it isn't declined.
            ControlSwitchStep.Approve => (L10n.Get("SwitchStepApprove"), L10n.Get("SwitchStepApproveHelp")),
            ControlSwitchStep.MakerOff => (L10n.Format("SwitchStepTurnOff0", MakerName()), null),
            ControlSwitchStep.GHelperOff => (L10n.Format("SwitchStepClose0", ControlAppName(ControlSoftware.GHelper)), null),
            ControlSwitchStep.MakerOn => (L10n.Format("SwitchStepTurnOn0", MakerName()), null),
            ControlSwitchStep.GHelperOn => (L10n.Format("SwitchStepStart0", ControlAppName(ControlSoftware.GHelper)), null),
            ControlSwitchStep.Widget => (L10n.Get("SwitchStepWidget"), null),
            ControlSwitchStep.Controls => (L10n.Get("SwitchStepControls"), null),
            _ => (L10n.Get("SwitchStepFinish"), null),
        };

        /// <summary>The display name of a control app, from what was detected; its usual name when it wasn't.</summary>
        private static string ControlAppName(string id)
        {
            foreach (var app in PowerService.ControlChoices)
                if (app.Id == id) return app.Name;
            if (PowerService.ControlOwner.Id == id) return PowerService.ControlOwner.Name;
            return id switch
            {
                ControlSoftware.ArmouryCrate => "Armoury Crate",
                ControlSoftware.LegionSpace => "Legion Space",
                ControlSoftware.GHelper => "G-Helper",
                ControlSoftware.HandheldCompanion => "Handheld Companion",
                _ => PowerService.OemSoftware,
            };
        }

        /// <summary>The device maker's software (Armoury Crate, Legion Space), whichever app has the device now.</summary>
        private static string MakerName()
        {
            foreach (var app in PowerService.ControlChoices)
                if (app.Maker) return app.Name;
            if (PowerService.ControlOwner is { Maker: true } owner) return owner.Name;
            return Services.Devices.Handheld.Current.OemSoftware ?? "Armoury Crate";
        }

        /// <summary>Rows in Settings follow power control (power defaults, hold shortcuts, the living-room row): build them again.</summary>
        private void RefreshPowerViews()
        {
            if (_settings.Active is { } settings) settings.Rebuild();
            else if (_host.TopPanel is PadPanel top) top.List.RefreshValues();
            // Its line about boosting goes once the helper is renewed.
            _gameMenu.RefillTab(MenuTab.Performance);
        }

        /// <summary>The control apps on offer, by id (choices and keep rows): the Performance control rows compare it to tell when they changed.</summary>
        internal static string ControlChoicesKey() => string.Join("|", PowerService.ControlChoices.Select(app => app.Id))
            + "#" + string.Join("|", PowerService.KeepChoices.Select(app => app.Id)) + (PowerService.NothingInControl ? "#off" : "");

        /// <summary>
        /// "Also running: G-Helper. Both act on power limits and the controller (mode and button mapping)." for the
        /// control apps that run beside the one in control; null when none does.
        /// </summary>
        internal static string? AlsoRunningNote(ControlStatus status)
        {
            if (status.AlsoRunning.Count == 0) return null;
            var names = status.AlsoRunning.Select(app => IsKeptIn(status, app.Id) ? L10n.Format("AppKept0", app.Name) : app.Name);
            var sentences = new List<string> { L10n.Format("ControlAlsoRunning0", JoinNames(names)) };
            if (ConflictText(status) is { } conflicts) sentences.Add(conflicts);
            // G-Helper beside Scarlett with its controller mode on Auto turns the controls into a mouse outside games:
            // say which of its settings ends that.
            string gHelper = ControlAppName(ControlSoftware.GHelper);
            if (status.Scarlett && status.Conflicts.Any(conflict =>
                    conflict.Resource.HasFlag(ControlResource.Controller) && conflict.Apps.Contains(gHelper)))
                sentences.Add(L10n.Get("GHelperControllerAdvice"));
            return JoinSentences(sentences);
        }

        private static bool IsKeptIn(ControlStatus status, string id) => status.Kept.Any(kept => kept.Id == id);

        /// <summary>The apps running beside the one in control that the user didn't choose to keep: the ones to name, turn off or ask about.</summary>
        internal static List<ControlAppState> NotKept(ControlStatus status) =>
            status.AlsoRunning.Where(app => !IsKeptIn(status, app.Id)).ToList();

        /// <summary>
        /// What the running parties both act on, from <see cref="ControlStatus.Conflicts"/>: one sentence per set of
        /// parties ("Both act on power limits and the hardware buttons."); null when nothing overlaps.
        /// </summary>
        private static string? ConflictText(ControlStatus status)
        {
            // The one in control and everything else running: with only two, "Both" says who.
            int parties = status.AlsoRunning.Count + 1;
            var sentences = new List<string>();
            foreach (var group in status.Conflicts.GroupBy(conflict => string.Join("\n", conflict.Apps)))
            {
                var apps = group.First().Apps;
                if (apps.Count < 2) continue;
                string what = JoinNames(group.SelectMany(conflict => ResourceNames(conflict.Resource)).Distinct());
                sentences.Add(apps.Count == 2 && parties == 2 ? L10n.Format("ControlBothActOn0", what)
                    : apps.Count == 2 ? L10n.Format("ControlTwoActOn012", apps[0], apps[1], what)
                    : L10n.Format("ControlAllActOn01", JoinNames(apps), what));
            }
            return sentences.Count == 0 ? null : JoinSentences(sentences);
        }

        private static IEnumerable<string> ResourceNames(ControlResource resource)
        {
            if (resource.HasFlag(ControlResource.Power)) yield return L10n.Get("ControlResourcePower");
            if (resource.HasFlag(ControlResource.Controller)) yield return L10n.Get("ControlResourceController");
            if (resource.HasFlag(ControlResource.Buttons)) yield return L10n.Get("ControlResourceButtons");
        }

        /// <summary>"A", "A and B", "A, B and C", in the language's own words.</summary>
        internal static string JoinNames(IEnumerable<string> names)
        {
            var list = names.ToList();
            if (list.Count <= 1) return list.Count == 0 ? "" : list[0];
            string head = list[0];
            for (int i = 1; i < list.Count - 1; i++) head = L10n.Format("ListMore01", head, list[i]);
            return L10n.Format("ListAnd01", head, list[^1]);
        }

        /// <summary>Sentences one after another: a space after one that ends in Latin punctuation, none after "。".</summary>
        private static string JoinSentences(IReadOnlyList<string> sentences)
        {
            var text = new System.Text.StringBuilder();
            foreach (var sentence in sentences)
            {
                if (text.Length > 0 && text[text.Length - 1] < 0x2E80) text.Append(' ');
                text.Append(sentence);
            }
            return text.ToString();
        }

        private bool _armouryCrateAsked;

        /// <summary>
        /// When Scarlett comes to the front: if it controls performance but other control apps run again (another app
        /// switched Armoury Crate back on, G-Helper was started for its fans or lighting), name each of them and what they
        /// act on alongside Scarlett, and offer to switch them off again (one prompt), to hand the device to one of them,
        /// or to leave it. An app Scarlett can't switch (Handheld Companion) is named as one to close by hand. Asked once
        /// per session. With another app in control there is no prompt: the Performance control row says what runs.
        /// </summary>
        internal async Task CheckArmouryCrateAsync()
        {
            if (_armouryCrateAsked || _switchingControl || !PowerService.Supported || !PowerService.ScarlettControl
                || !SettingsStore.Data.OnboardingCompleted) return;
            string? reason = await Task.Run(() => PowerService.TakenBackReason());
            if (reason == null || _armouryCrateAsked || _switchingControl || !PowerService.ScarlettControl
                || _tour.TourActive || _host.TopPanel != null || _gameMenu.IsOpen || _gamePage.IsOpen || _host.Launching) return;
            _armouryCrateAsked = true;
            var status = PowerService.ControlStatus;
            // Kept apps run beside Scarlett on purpose: never named, turned off or asked about here.
            var running = NotKept(status);
            DebugLogger.Log($"[Power] {PowerService.OemSoftware} is back on: {reason}; running: {string.Join(", ", running.Select(app => app.Name))}");

            var rows = new List<PadRow>();
            string title;
            if (running.Count == 0)
            {
                // The maker's software was switched back on but isn't running yet: today's wording.
                title = PowerService.Oem(L10n.Get("ArmouryCrateIsBackOn"));
                rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("AnotherAppTurnedArmouryCrateBackOn")), Enabled = false,
                    Detail = PowerService.Oem(L10n.Get("AnotherAppTurnedArmouryCrateBackOnDescription")) });
                rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("TurnArmouryCrateOffAgain")), Glyph = "",
                    Detail = PowerService.Oem(L10n.Get("TurnArmouryCrateOffAgainDescription")),
                    Invoke = () => { _host.ClosePanel(); RetakeArmouryCrate(); } });
                rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformance")), Glyph = "",
                    Detail = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformanceDescription")),
                    Invoke = () => { _host.ClosePanel(); TogglePowerControl(); } });
            }
            else
            {
                string names = JoinNames(running.Select(app => app.Name));
                title = running.Count == 1 ? PowerService.Oem(L10n.Get("ArmouryCrateIsBackOn"), running[0].Name)
                    : L10n.Format("ControlAppsBackOn0", names);
                rows.Add(new PadRow { Label = L10n.Format("ControlRunningBesideScarlett0", names), Enabled = false,
                    Detail = ConflictText(status) ?? L10n.Get("DeviceControlOnlyOne") });
                var scripted = running.Where(app => app.Scripted).ToList();
                if (scripted.Count > 0)
                    rows.Add(new PadRow { Label = L10n.Format("TurnAppsOffAgain0", JoinNames(scripted.Select(app => app.Name))), Glyph = "",
                        Detail = L10n.Get("TurnArmouryCrateOffAgainDescription"),
                        Invoke = () => { _host.ClosePanel(); RetakeArmouryCrate(); } });
                foreach (var app in running.Where(app => !app.Scripted))
                    rows.Add(new PadRow { Label = L10n.Format("CloseAppByHand0", app.Name), Enabled = false,
                        Detail = L10n.Format("CloseAppByHandDescription0", app.Name) });
                foreach (var app in scripted)
                {
                    string id = app.Id;
                    rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformance"), app.Name), Glyph = "",
                        Detail = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformanceDescription"), app.Name),
                        Invoke = () => { _host.ClosePanel(); SwitchControl(id); } });
                }
                foreach (var app in running.Where(PowerService.CanKeep))
                {
                    string id = app.Id, name = app.Name;
                    rows.Add(new PadRow { Label = L10n.Format("KeepAppRunning0", name), Glyph = "\uE718",
                        Detail = L10n.Format("KeepAppRunningPromptDescription0", name),
                        Invoke = () =>
                        {
                            PowerService.SetKept(id, true);
                            _host.ClosePanel();
                            _host.ShowToast(L10n.Format("AppStaysOnBesideScarlett0", name));
                        } });
                }
                if (scripted.Count == 0)
                    rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformance")), Glyph = "",
                        Detail = PowerService.Oem(L10n.Get("LetArmouryCrateControlPerformanceDescription")),
                        Invoke = () => { _host.ClosePanel(); TogglePowerControl(); } });
            }
            rows.Add(new PadRow { Label = L10n.Get("NotNow"), Glyph = "", Detail = L10n.Get("AskAgainTheNextTimeScarlettStarts"), Invoke = _host.ClosePanel });

            var p = new PadPanel(PanelSide.Right, L10n.Get("PerformanceSection"), title, 480);
            p.List.SetRows(rows, 1);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("NotNow")));
            _host.OpenPanel(p);
        }

        // ── Armoury Crate opened while Scarlett has the device ─────────────

        /// <summary>The Armoury Crate process the handover was last offered for, so one window is asked about once.</summary>
        private int _armouryCrateOfferedTo;

        /// <summary>When the player last chose to keep Scarlett over Armoury Crate (ArmouryCrateApp.KeepQuietMs).</summary>
        private long _keptScarlettAt = long.MinValue / 2;

        /// <summary>
        /// A window came to the front: if it is the Armoury Crate app while Scarlett controls the device, offer the
        /// handover (<see cref="ArmouryCrateApp"/>). Armoury Crate can't start with its services switched off, and asks
        /// for administrator approval again each time it opens. UI thread.
        /// </summary>
        private void OnForegroundChanged()
        {
            try
            {
                // The cheap checks first: this runs on every change of the window in front.
                if (!PowerService.ScarlettControl || PowerService.Backend is not AllyPower || !PowerService.Supported
                    || !SettingsStore.Data.OnboardingCompleted || _switchingControl) return;
                IntPtr window = LaunchMonitor.Foreground;
                int pid = DesktopControlsService.WindowProcessId(window);
                string? program = ProgramName(pid);
                if (!ArmouryCrateApp.Offer(PowerService.ScarlettControl, armouryCrateDevice: true, _switchingControl, program, pid,
                    _armouryCrateOfferedTo, Environment.TickCount64 - _keptScarlettAt)) return;
                _armouryCrateOfferedTo = pid;
                // Scarlett's own check when it comes to the front would ask about Armoury Crate too: one ask is enough.
                _armouryCrateAsked = true;
                if (DesktopMode.Active)
                {
                    // Scarlett's window stays hidden in desktop mode: say where to switch in a Windows notification instead.
                    DebugLogger.Log($"[Power] {program} opened while Scarlett controls performance (desktop mode): notification");
                    Notify(L10n.Get("ArmouryCrateOpenedWhileOffNotice"));
                    return;
                }
                DebugLogger.Log($"[Power] {program} opened while Scarlett controls performance: offering the handover");
                App.ShowFromLink();
                _dispatcher.TryEnqueue(() => OfferArmouryCrateHandover(window));
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] Armoury Crate check failed: {ex.Message}"); }
        }

        /// <summary>
        /// The handover prompt: hand the device to Armoury Crate (the normal switch, one admin prompt, which turns its
        /// services back on), or keep Scarlett (Armoury Crate's window is asked to close, since it can't work).
        /// </summary>
        private void OfferArmouryCrateHandover(IntPtr window)
        {
            if (_switchingControl || !PowerService.ScarlettControl || _tour.TourActive) return;
            if (_host.TopPanel != null) _host.ClosePanel();
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("ArmouryCrateOpenedWhileOff"), Enabled = false,
                    Detail = L10n.Get("ArmouryCrateOpenedWhileOffDescription") },
                new() { Label = L10n.Get("LetArmouryCrateControlPerformance"), Glyph = "\uE7E8",
                    Detail = L10n.Get("ArmouryCrateOpenedHandOverDescription"),
                    Invoke = () => { _host.ClosePanel(); SwitchControl(ControlSoftware.ArmouryCrate); } },
                new() { Label = L10n.Get("KeepScarlett"), Glyph = "\uE945",
                    Detail = L10n.Get("KeepScarlettDescription"),
                    Invoke = () =>
                    {
                        _keptScarlettAt = Environment.TickCount64;
                        _host.ClosePanel();
                        CloseWindow(window);
                    } },
            };
            var p = new PadPanel(PanelSide.Right, L10n.Get("PerformanceSection"), L10n.Get("ArmouryCrateIsOff"), 480);
            p.List.SetRows(rows, 1);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("NotNow")));
            _host.OpenPanel(p);
        }

        private static string? ProgramName(int pid)
        {
            if (pid <= 4) return null;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return process.ProcessName;
            }
            catch { return null; }
        }

        /// <summary>Ask a window to close, as its close button does. An elevated window ignores it (Windows' isolation): logged.</summary>
        private static void CloseWindow(IntPtr window)
        {
            if (window == IntPtr.Zero) return;
            if (!PostMessage(window, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero))
                DebugLogger.Log($"[Power] asking Armoury Crate's window to close failed ({Marshal.GetLastWin32Error()})");
            else DebugLogger.Log("[Power] kept Scarlett: asked Armoury Crate's window to close");
        }

        /// <summary>A Windows notification from Scarlett. Never throws.</summary>
        private static void Notify(string text)
        {
            try
            {
                var xml = new Windows.Data.Xml.Dom.XmlDocument();
                xml.LoadXml("<toast><visual><binding template=\"ToastGeneric\"><text></text><text></text></binding></visual></toast>");
                var texts = xml.GetElementsByTagName("text");
                texts[0].InnerText = "Scarlett";
                texts[1].InnerText = text;
                Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier().Show(new Windows.UI.Notifications.ToastNotification(xml));
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] notification failed: {ex.Message}"); }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        // async void: see SwitchControl.
        /// <summary>Scarlett is in control but other apps came back: switch them off again, with the progress window.</summary>
        private async void RetakeArmouryCrate()
        {
            if (_switchingControl || ThemePreview.Holds(PreviewGate.ControlSwitch)) return;
            _switchingControl = true;
            try
            {
                if (await PowerService.SwitchBlockedByAsync(null) is { } blocking)
                {
                    _host.ShowToast(L10n.Format("CloseAppToSwitchDeviceControl", blocking));
                    return;
                }
                // Named before the switch: afterwards nothing else runs.
                var back = NotKept(PowerService.ControlStatus).Where(app => app.Scripted).Select(app => app.Name).ToList();
                string success = back.Count switch
                {
                    0 => PowerService.Oem(L10n.Get("ArmouryCrateIsOffAgainScarlettControlsPerformance"), MakerName()),
                    1 => PowerService.Oem(L10n.Get("ArmouryCrateIsOffAgainScarlettControlsPerformance"), back[0]),
                    _ => L10n.Format("AppsAreOffAgain0", JoinNames(back)),
                };
                var plan = await PowerService.PlanSwitchAsync(null, retake: true);
                await RunSwitchAsync("Scarlett", success, plan, PowerService.RetakeControlAsync);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] switching {PowerService.OemSoftware} off again failed: {ex.GetType().Name} {ex.Message}");
                _host.ShowToast(L10n.Get("NotChangedAdminPromptDeclined"));
            }
            finally { _switchingControl = false; }
            RefreshPowerViews();
        }

        /// <summary>
        /// When Scarlett comes to the front on an Ally that G-Helper controls: G-Helper's Auto controller mode puts the
        /// built-in controls in mouse mode whenever no game is rendering, which includes Scarlett's own screens, so the
        /// gamepad stops reaching Scarlett. Say so and offer the two ways out: Gamepad mode in G-Helper, or Scarlett
        /// control (which switches G-Helper off). Shares the one ask per session with the other check; "Keep G-Helper"
        /// ends it for good. Rows can be tapped: the controls may well be a mouse right now.
        /// </summary>
        internal async Task CheckGHelperControllerModeAsync()
        {
            if (_armouryCrateAsked || _switchingControl || PowerService.ScarlettControl || DeviceProfile.IsLivingRoom
                || AllyModel.Current == null || SettingsStore.Data.GHelperMouseModeNoticeDismissed
                || !SettingsStore.Data.OnboardingCompleted) return;
            bool auto = await Task.Run(() =>
            {
                ControlApps.Refresh();
                return PowerService.ControlOwner is { Id: ControlSoftware.GHelper, Running: true } && ControlApps.GHelperControllerModeAuto();
            });
            if (!auto || PowerService.ScarlettControl || _armouryCrateAsked || _switchingControl
                || _tour.TourActive || _host.TopPanel != null || _gameMenu.IsOpen || _gamePage.IsOpen || _host.Launching) return;
            _armouryCrateAsked = true;
            DebugLogger.Log("[Power] G-Helper is in control with its controller mode on Auto: the controls become a mouse outside games");

            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("GHelperMouseMode"), Enabled = false, Detail = L10n.Get("GHelperMouseModeDescription") },
            };
            if (PowerService.Supported)
                rows.Add(new PadRow { Label = L10n.Get("LetScarlettControlPerformance"), Glyph = "\uE945",
                    Detail = L10n.Get("GHelperLetScarlettControlDescription"),
                    Invoke = () => { _host.ClosePanel(); SwitchControl(null); } });
            rows.Add(new PadRow { Label = L10n.Get("GHelperKeep"), Glyph = "\uE7E8", Detail = L10n.Get("GHelperKeepDescription"),
                Invoke = () => { SettingsStore.Data.GHelperMouseModeNoticeDismissed = true; SettingsStore.Save(); _host.ClosePanel(); } });
            rows.Add(new PadRow { Label = L10n.Get("NotNow"), Glyph = "\uE711", Detail = L10n.Get("AskAgainTheNextTimeScarlettStarts"), Invoke = _host.ClosePanel });
            var p = new PadPanel(PanelSide.Right, L10n.Get("Controller"), "G-Helper", 480);
            p.List.SetRows(rows, 1);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("NotNow")));
            _host.OpenPanel(p);
        }

        /// <summary>
        /// When Scarlett comes to the front: the mirror of <see cref="CheckArmouryCrateAsync"/>. The setting says Armoury
        /// Crate controls performance, but Armoury Crate is switched off: a switch to Scarlett that didn't finish (Scarlett
        /// closed while the admin prompt was up). Nothing manages power then, and the Command Center button does nothing.
        /// Offer to finish the switch or turn Armoury Crate back on. Asked once per session, like the other check.
        /// </summary>
        internal async Task CheckUnfinishedSwitchAsync()
        {
            if (_armouryCrateAsked || _switchingControl || !PowerService.Supported || PowerService.ScarlettControl
                || !SettingsStore.Data.OnboardingCompleted) return;
            bool unfinished = await Task.Run(() => PowerService.SwitchUnfinished());
            if (!unfinished || PowerService.ScarlettControl || _armouryCrateAsked || _switchingControl
                || _tour.TourActive || _host.TopPanel != null || _gameMenu.IsOpen || _gamePage.IsOpen || _host.Launching) return;
            _armouryCrateAsked = true;
            DebugLogger.Log($"[Power] {PowerService.OemSoftware} is off but the setting says it controls performance: a switch didn't finish");

            var p = new PadPanel(PanelSide.Right, L10n.Get("PerformanceSection"), L10n.Get("NothingIsControllingPerformance"), 480);
            p.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("ASwitchDidNotFinish"), Enabled = false,
                    Detail = PowerService.ControlOwner.Id == ControlSoftware.LegionSpace
                        ? L10n.Get("LegionSpaceIsOffDescription") : PowerService.Oem(L10n.Get("ASwitchDidNotFinishDescription")) },
                new PadRow { Label = L10n.Get("LetScarlettControlPerformance"), Glyph = "\uE945",
                    Detail = PowerService.Oem(L10n.Get("LetScarlettControlPerformanceDescription")),
                    Invoke = () => { _host.ClosePanel(); FinishScarlettControl(); } },
                new PadRow { Label = PowerService.Oem(L10n.Get("TurnArmouryCrateBackOn")), Glyph = "\uE7E8",
                    Detail = PowerService.Oem(L10n.Get("TurnArmouryCrateBackOnDescription")),
                    Invoke = () => { _host.ClosePanel(); TurnArmouryCrateBackOn(); } },
                new PadRow { Label = L10n.Get("NotNow"), Glyph = "\uE711", Detail = L10n.Get("AskAgainTheNextTimeScarlettStarts"), Invoke = _host.ClosePanel },
            }, 1);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("NotNow")));
            _host.OpenPanel(p);
        }

        /// <summary>
        /// When Scarlett comes to the front after it gave the device back as it closed (<see cref="GiveBackAndClose"/>): offer
        /// to take it again. Shares the one ask per session; "Keep Armoury Crate" ends it for good, "Not now" until the next
        /// start. With the app switched off meanwhile, <see cref="CheckUnfinishedSwitchAsync"/> asks instead.
        /// </summary>
        internal async Task CheckGivenBackAsync()
        {
            bool Wanted() => SettingsStore.Data.ControlGivenBackOnClose && !_armouryCrateAsked && !_switchingControl
                && PowerService.Supported && !PowerService.ScarlettControl && SettingsStore.Data.OnboardingCompleted;
            if (!Wanted()) return;
            bool unfinished = await Task.Run(() => PowerService.SwitchUnfinished());
            // Switched off by hand since: nothing is in control then, though no switch of Scarlett's is unfinished.
            if (unfinished || PowerService.NothingInControl || !Wanted() || _tour.TourActive || _host.TopPanel != null || _gameMenu.IsOpen || _gamePage.IsOpen) return;
            _armouryCrateAsked = true;
            string name = PowerService.ControlOwner.Name;
            DebugLogger.Log($"[Power] {name} got the device back when Scarlett closed: offering to take it again");

            var p = new PadPanel(PanelSide.Right, L10n.Get("PerformanceSection"), PowerService.Oem(L10n.Get("ArmouryCrateIsBackOn"), name), 480);
            p.List.SetRows(new[]
            {
                new PadRow { Label = PowerService.Oem(L10n.Get("ArmouryCrateIsControllingPerformance"), name), Enabled = false,
                    Detail = L10n.Get("TurnedBackOnWhenScarlettClosed") },
                new PadRow { Label = L10n.Get("LetScarlettControlPerformance"), Glyph = "\uE945",
                    Detail = PowerService.Oem(L10n.Get("UseScarlettPerformanceControlDescription"), name),
                    Invoke = () => { _host.ClosePanel(); SwitchControl(null); } },
                new PadRow { Label = PowerService.Oem(L10n.Get("KeepArmouryCrate"), name), Glyph = "\uE7E8",
                    Detail = L10n.Get("ScarlettWontAskAgainAtStart"),
                    Invoke = () => { SettingsStore.Data.ControlGivenBackOnClose = false; SettingsStore.Save(); _host.ClosePanel(); } },
                new PadRow { Label = L10n.Get("NotNow"), Glyph = "\uE711", Detail = L10n.Get("AskAgainTheNextTimeScarlettStarts"), Invoke = _host.ClosePanel },
            }, 1);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("NotNow")));
            _host.OpenPanel(p);
        }

        /// <summary>Armoury Crate is already off: only the setting changes, so there is no admin prompt.</summary>
        private async void FinishScarlettControl()
        {
            if (_switchingControl || ThemePreview.Holds(PreviewGate.ControlSwitch)) return;
            _switchingControl = true;
            try
            {
                bool ok = await PowerService.FinishScarlettControlAsync();
                _host.ShowToast(ok ? L10n.Get("ScarlettNowControlsPerformance") : L10n.Get("NotChangedAdminPromptDeclined"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] finishing the switch failed: {ex.GetType().Name} {ex.Message}");
                _host.ShowToast(L10n.Get("NotChangedAdminPromptDeclined"));
            }
            finally { _switchingControl = false; }
            RefreshPowerViews();
        }

        private async void TurnArmouryCrateBackOn()
        {
            if (_switchingControl || ThemePreview.Holds(PreviewGate.ControlSwitch)) return;
            _switchingControl = true;
            try
            {
                _host.ShowToast(PowerService.Oem(L10n.Get("ApproveAdminPromptTurnArmouryBackOn")), NoticeKind.Working);
                ArmouryCrateServices.StartBlocked = false;
                bool ok = await PowerService.TurnOemSoftwareBackOnAsync();
                _host.ShowToast(ok ? PowerService.Oem(L10n.Get("ArmouryCrateControlsPerformanceAgain")) : NotChanged());
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] turning {PowerService.OemSoftware} back on failed: {ex.GetType().Name} {ex.Message}");
                _host.ShowToast(L10n.Get("NotChangedAdminPromptDeclined"));
            }
            finally { _switchingControl = false; }
            RefreshPowerViews();
        }
    }
}
