using System.Collections.Generic;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using Windows.UI;
using Scarlett.Services.Power;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Writes the stick lighting chosen in Settings (<see cref="StickLighting"/>) to the Ally's controller chip, the
    /// reports <see cref="StickLightingReports"/> builds. Armoury Crate sets the lights when it has the device; with
    /// Scarlett in control nothing did until this. Rules:
    /// <list type="bullet">
    /// <item>Nothing is written until the user changed a lighting row once (the setting is null until then), so
    /// installing Scarlett leaves everyone's lights, and Windows' Dynamic Lighting settings, as they were.</item>
    /// <item>Only while Scarlett may set the lights (<see cref="ControlSoftware.LightingHeldBy"/>): Scarlett in control
    /// and no other control app running. Otherwise they are left to that app.</item>
    /// <item>Written again when Scarlett gets the lights back, at start, after the chip resets (with the mapping) and after
    /// the device wakes, in case something changed them meanwhile; dark while download mode has the screen off.</item>
    /// </list>
    /// <para>The device is looked at once shortly after start (<see cref="Path"/>). Where the controller is a Windows
    /// Dynamic Lighting device (the ROG Xbox Ally X), Windows drives it and its chip ignores Aura while it does. Two ways
    /// there (<see cref="Mode"/>):</para>
    /// <list type="bullet">
    /// <item>On the controller (the default): Scarlett turns Dynamic Lighting off for the controller
    /// (<see cref="DynamicLightingSwitch"/>, the original remembered), lets go of any lamps it holds and sends the Aura
    /// reports, which stay in the controller during games. A moment later it looks whether Windows let go; if Windows
    /// still manages the controller it turns Dynamic Lighting off for every device too, then sends the reports once
    /// more. What Scarlett turned off is put back when it stops setting the lights this way: the user picks the
    /// Windows way, or another control app takes the lights. Not on exit, and not for "off": the lights stay as set.</item>
    /// <item>Through Windows Dynamic Lighting (<see cref="AllyLampArray"/>), whenever Windows gives Scarlett the lamps.
    /// When it doesn't, the Aura reports are sent as well: they take when Dynamic Lighting leaves the controller alone.</item>
    /// </list>
    /// Elsewhere: Aura. Every write runs off the UI thread and logs its failures instead of throwing.
    /// </summary>
    internal static class AllyLighting
    {
        private static LampArray? _active;
        internal static async Task<string> ApplyAsync(uint rgb, int brightness)
        {
            if (AllyModel.Current == null) return "A recognized ROG Ally is required.";
            try
            {
                var candidates = new List<LampArray>();
                foreach (var device in await DeviceInformation.FindAllAsync(LampArray.GetDeviceSelector()))
                {
                    var lamp = await LampArray.FromIdAsync(device.Id);
                    if (lamp != null && lamp.IsConnected && lamp.HardwareVendorId == 0x0B05 &&
                        lamp.LampArrayKind == LampArrayKind.GameController)
                        candidates.Add(lamp);
                }
                if (candidates.Count != 1)
                    return candidates.Count == 0 ? "No ASUS controller lighting interface exposed by Windows." : "Multiple ASUS lighting controllers found; disconnect extras before applying.";
                var target = candidates[0];
                if (!target.IsAvailable) return "Lighting control unavailable; check Windows Dynamic Lighting and Armoury Crate.";
                target.BrightnessLevel = Math.Clamp(brightness, 0, 100) / 100.0;
                target.SetColor(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
                _active = target;
                return "Lighting request sent. Verify the rings on your Ally.";
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lighting] {ex.Message}");
                return "Windows could not apply lighting.";
            }
        }

        private static readonly object _gate = new();
        /// <summary>Held for every read-decide-write of Windows' Dynamic Lighting switch.</summary>
        private static readonly object _switchGate = new();
        /// <summary>The effect last kept with "apply" in this run; null: none yet (so the first write applies).</summary>
        private static byte? _applied;
        private static StickLightingReports.Look? _lastLook;
        private static long _lastAt;
        private static volatile bool _dark, _mayWrite, _started;
        /// <summary>Whether this run saw, with Scarlett in front, what Windows did after the switch.</summary>
        private static volatile bool _verified;
        private static int _verifying;
        private static volatile StickLightingPath _path = StickLightingPath.Unknown;
        /// <summary>Windows' Dynamic Lighting switch as last read (for Settings; never read on the UI thread).</summary>
        private static volatile DynamicLightingValues? _switchSeen;
        private static Task? _detect;

        /// <summary>
        /// The models whose lighting protocol is documented: the ROG Ally, Ally X, ROG Xbox Ally, Xbox Ally X and the X20.
        /// An Ally Scarlett doesn't know yet gets no lighting rows.
        /// </summary>
        public static bool Supported => AllyModel.Current?.BoardPrefix is "RC71L" or "RC72L" or "RC73Y" or "RC73X" or AllyModel.XboxAllyX20Board;

        /// <summary>
        /// Who has the lights instead of Scarlett, or null when Scarlett may set them. InControl: that app has the device
        /// (Scarlett isn't in control); otherwise it runs beside Scarlett. From the last look: never blocks.
        /// </summary>
        public static (string Name, bool InControl)? HeldBy()
        {
            var status = PowerService.ControlStatus;
            return ControlSoftware.LightingHeldBy(status, ControlApps.GHelperControllerMode) is { } app ? (app.Name, !status.Scarlett) : null;
        }

        /// <summary>What the device is (Unknown until the look a moment after start).</summary>
        public static StickLightingPath Path => _path;

        /// <summary>How the user wants a Dynamic Lighting controller's lights set (the default: on the controller).</summary>
        public static StickLightingMode Mode => StickLightingLamps.ModeOf(SettingsStore.Data.StickLightingWay);

        /// <summary>Whether Scarlett has Windows Dynamic Lighting values of the user's to put back.</summary>
        private static bool SwitchedOff => SettingsStore.Data.DynamicLightingRemembered is { } remembered && !remembered.IsEmpty();

        /// <summary>Whether the stick lights are a Windows Dynamic Lighting device (Settings offers the two ways).</summary>
        public static bool DynamicLightingDevice => StickLightingLamps.IsDynamicLightingDevice(_path, SwitchedOff);

        /// <summary>How the lights are written now (for the brightness notes).</summary>
        public static StickLightingPath WritePath => StickLightingLamps.WritePath(_path, Mode, SwitchedOff);

        /// <summary>Which Windows Dynamic Lighting row Settings shows.</summary>
        public static StickDynamicLightingRow DynamicLightingRow => StickLightingLamps.DynamicLightingRow(_path, Mode, SwitchedOff);

        /// <summary>Windows' Dynamic Lighting switch for the controller, as last read.</summary>
        public static DynamicLightingShown SwitchShown => DynamicLightingSwitch.Shown(_switchSeen);

        /// <summary>The note under the switch's row in "On the controller" mode.</summary>
        public static DynamicLightingNote SwitchNote =>
            DynamicLightingSwitch.NoteFor(SettingsStore.Data.StickLighting != null, SwitchShown, SwitchedOff);

        /// <summary>Once, at start (UI thread): follow who has the lights, and put Scarlett's on if it set them before.</summary>
        public static void Start()
        {
            if (_started || !Supported) return;
            _started = true;
            _mayWrite = HeldBy() == null;
            PowerService.ControlStatusChanged += OnControlStatusChanged;
            AllyLampArray.Regained += () => Reapply("Windows gave Scarlett the lamps again");
            // Only looks for the device (and reads Windows' switch): nothing is asked of Windows before the user set the lights.
            _ = DetectPath();
            // Looks for the control apps first: the first look may not have run yet, and G-Helper may be running.
            Reapply("start", 2000, lookFirst: true);
        }

        /// <summary>The user changed a lighting row (already saved): write it now.</summary>
        public static void Changed() => _ = Task.Run(() => WriteNow("changed in Settings", user: true));

        /// <summary>
        /// The user changed the way to the lights (already saved): put Windows' switch back or turn it off, and write
        /// the lights the new way.
        /// </summary>
        public static void ModeChanged() => _ = Task.Run(() =>
        {
            DebugLogger.Log($"[Lighting] the lights are now set {(Mode == StickLightingMode.Windows ? "through Windows Dynamic Lighting" : "on the controller")}");
            lock (_gate) _applied = null;
            _verified = false;
            WriteNow("the way to the lights changed in Settings", user: true);
        });

        /// <summary>
        /// Write the lights again (the chip reset, the device woke), after <paramref name="delayMs"/> for a chip that is
        /// still coming up. A write of the same look in the last few seconds counts. <paramref name="lookFirst"/>: look
        /// for the control apps again before deciding whether the lights are Scarlett's.
        /// </summary>
        public static void Reapply(string why, int delayMs = 0, bool lookFirst = false)
        {
            if (!Supported || SettingsStore.Data.StickLighting == null) return;
            _ = Task.Run(async () =>
            {
                if (delayMs > 0) await Task.Delay(delayMs);
                await DetectPath();
                if (lookFirst)
                {
                    try { ControlApps.Refresh(); }
                    catch (Exception ex) { DebugLogger.Log($"[Lighting] looking for control apps failed: {ex.Message}"); }
                }
                WriteNow(why, user: false);
            });
        }

        /// <summary>
        /// Download mode's screen-off: the lights go dark with the screen and come back after. Blocks (a few
        /// milliseconds): call it off the UI thread, before the controller is switched off and after it is back on.
        /// </summary>
        public static void SetDark(bool dark)
        {
            if (_dark == dark) return;
            _dark = dark;
            // No look at Windows afterwards: the controller is about to be switched off, or has just come back.
            WriteNow(dark ? "dark with the screen" : "back on with the screen", user: false, verify: false);
        }

        private static void OnControlStatusChanged()
        {
            bool may = HeldBy() == null;
            if (may == _mayWrite) return;
            _mayWrite = may;
            if (!may)
            {
                _ = Task.Run(() =>
                {
                    // Let Windows pass the Dynamic Lighting lamps on to the next app in line, and give Windows back its
                    // Dynamic Lighting switch: the app that has the lights now (Armoury Crate) may light them through it.
                    if (_path == StickLightingPath.LampArray) AllyLampArray.Release("another app has the lights");
                    RestoreSwitch("another app has the lights");
                });
                return;
            }
            // The app that had the lights may have changed them, effect included: apply Scarlett's again.
            lock (_gate) _applied = null;
            _verified = false;
            Reapply("Scarlett has the lights again");
        }

        /// <summary>
        /// Looks once for a Dynamic Lighting controller (see the class notes). Later calls return the same look, until
        /// Scarlett puts Windows' switch back on a device Windows didn't list (it may list it again).
        /// </summary>
        private static Task DetectPath()
        {
            lock (_gate)
            {
                return _detect ??= Task.Run(() =>
                {
                    var path = StickLightingLamps.PathFor(AllyLampArray.Detect());
                    _path = path;
                    if (path == StickLightingPath.LampArray || SwitchedOff)
                    {
                        RefreshSwitch();
                        DebugLogger.Log($"[Lighting] the stick lights are a Dynamic Lighting device{(path == StickLightingPath.LampArray ? "" : " (not listed now; Scarlett turned Dynamic Lighting off for it)")}: "
                            + (Mode == StickLightingMode.Windows
                                ? "set through Windows Dynamic Lighting, with Aura when Windows gives the lamps to another app"
                                : "set on the controller with Aura reports, with Windows Dynamic Lighting off for it"));
                    }
                    else DebugLogger.Log("[Lighting] no Dynamic Lighting device for the controller: the stick lights are set with Aura reports");
                });
            }
        }

        private static bool WantsSwitchOff() =>
            StickLightingLamps.WantsSwitchOff(SettingsStore.Data.StickLighting != null, HeldBy() == null, _path, Mode, SwitchedOff);

        private static void WriteNow(string why, bool user, bool verify = true)
        {
            try
            {
                if (!Supported || SettingsStore.Data.StickLighting == null) return;
                if (_path == StickLightingPath.Unknown) DetectPath().GetAwaiter().GetResult();
                var holder = HeldBy();
                // Windows' switch first: whatever Scarlett turned off goes back once it no longer sets the lights directly.
                if (!WantsSwitchOff()) RestoreSwitch(why);
                if (holder is { } held)
                {
                    DebugLogger.Log($"[Lighting] not written ({why}): {held.Name} has the lights");
                    if (_path == StickLightingPath.LampArray) AllyLampArray.Release("another app has the lights");
                    return;
                }
                var path = WritePath;
                // On the controller, on a Dynamic Lighting device: Windows lets go first, so the chip takes Aura.
                bool direct = Mode == StickLightingMode.Controller && path == StickLightingPath.Aura && DynamicLightingDevice;
                bool switched = false;
                if (direct)
                {
                    AllyLampArray.Release("the lights are set on the controller");
                    switched = TurnSwitchOff(why);
                }
                lock (_gate)
                {
                    // Read under the lock: of two quick changes, the one written last is always the latest setting.
                    if (SettingsStore.Data.StickLighting?.Copy() is not { } lighting) return;
                    if (path == StickLightingPath.LampArray)
                    {
                        if (AllyLampArray.Show(StickLightingLamps.LookFor(lighting, _dark), why)) return;
                        // Not Scarlett's now: Aura too, which the chip takes when Dynamic Lighting leaves it alone.
                        DebugLogger.Log($"[Lighting] {why}: sending the Aura reports as well, for a controller Dynamic Lighting leaves alone");
                    }
                    SendLocked(lighting, why, user);
                }
                // The first reports may have landed while Windows still held the controller: look, and send them again.
                if (direct && verify && (switched || !_verified)) StartVerify(why);
            }
            catch (Exception ex) { DebugLogger.Log($"[Lighting] writing failed ({why}): {ex.Message}"); }
        }

        private static void SendLocked(StickLighting lighting, string why, bool user)
        {
            var look = StickLightingReports.LookFor(lighting, _dark);
            bool apply = _applied != look.Effect;
            if (!user && !apply && _lastLook == look && Environment.TickCount64 - _lastAt < 3000) return;
            var reports = StickLightingReports.Reports(look, apply);
            if (AllyController.Send(reports, "lighting") is not { } taken)
            {
                DebugLogger.Log($"[Lighting] not written ({why}): the controller wasn't found");
                return;
            }
            // The summary (the chosen brightness, then what was sent for it), then each report and whether the
            // chip took it, so a test on the device shows exactly what reached it.
            DebugLogger.Log($"[Lighting] {why}: effect {look.Effect}, brightness {StickLightingReports.Level(lighting)}{(_dark || !lighting.On ? " (off)" : "")}"
                + $" sent as colour {look.R},{look.G},{look.B} and chip level {look.Level}{(apply ? ", applying" : "")}");
            // The rings show what the 0x5A reports say; the 0x5D ones are the level's second way in.
            bool shown = true, applied = false;
            for (int i = 0; i < reports.Count; i++)
            {
                DebugLogger.Log($"[Lighting]   {StickLightingReports.Describe(reports[i])}: {(taken[i] ? "ok" : "refused")}");
                if (reports[i][0] == StickLightingReports.ReportId && !taken[i]) shown = false;
                if (StickLightingReports.IsApply(reports[i]) && taken[i]) applied = true;
            }
            if (applied) _applied = look.Effect;
            if (!shown)
            {
                DebugLogger.Log($"[Lighting] not all written ({why}): the chip refused a report");
                return;
            }
            _lastLook = look;
            _lastAt = Environment.TickCount64;
        }

        // ── Windows' Dynamic Lighting switch ────────────────────────────

        /// <summary>
        /// Turns Dynamic Lighting off for the controller (and for every device, when Scarlett found before that the
        /// controller's own switch wasn't enough). True when a value was written.
        /// </summary>
        private static bool TurnSwitchOff(string why)
        {
            lock (_switchGate)
            {
                var remembered = SettingsStore.Data.DynamicLightingRemembered ?? new DynamicLightingRemembered();
                string? deviceId = AllyLampArray.DeviceId;
                bool wrote = DynamicLightingSwitch.TurnOffDevice(deviceId, remembered, () => SaveRemembered(remembered), why);
                wrote |= DynamicLightingSwitch.TurnOffGlobal(remembered, () => SaveRemembered(remembered));
                RefreshSwitch();
                return wrote;
            }
        }

        /// <summary>Puts back whatever Scarlett turned off (nothing when it turned nothing off).</summary>
        private static void RestoreSwitch(string why)
        {
            if (SettingsStore.Data.DynamicLightingRemembered is not { } remembered || remembered.IsEmpty()) return;
            lock (_switchGate)
            {
                DynamicLightingSwitch.RestoreAll(AllyLampArray.DeviceId, remembered, () => SaveRemembered(remembered), why);
                _verified = false;
                RefreshSwitch();
            }
            if (_path != StickLightingPath.LampArray)
            {
                // Windows didn't list the device while its Dynamic Lighting was off: look again once it is back on.
                lock (_gate)
                {
                    _detect = null;
                    _path = StickLightingPath.Unknown;
                }
            }
            // Windows takes the controller back in a moment: show Scarlett's lights through it then.
            if (Mode == StickLightingMode.Windows && HeldBy() == null)
                Reapply("Windows Dynamic Lighting is back on", DynamicLightingSwitch.SettleMs);
        }

        private static void SaveRemembered(DynamicLightingRemembered remembered)
        {
            SettingsStore.Data.DynamicLightingRemembered = remembered.IsEmpty() ? null : remembered;
            SettingsStore.Save();
        }

        private static void RefreshSwitch()
        {
            var values = DynamicLightingSwitch.Read(AllyLampArray.DeviceId, SettingsStore.Data.DynamicLightingRemembered?.DeviceKey);
            _switchSeen = values;
            DebugLogger.Log($"[Lighting] Windows Dynamic Lighting now: {values.Describe()}{(SwitchedOff ? " (Scarlett has values to put back)" : "")}");
        }

        /// <summary>
        /// After a switch: waits for Windows to act on it (<see cref="DynamicLightingSwitch.SettleMs"/>, off the UI
        /// thread) and sends the lights once more, since the first send may have reached a controller Windows still
        /// drove. One at a time.
        /// </summary>
        private static void StartVerify(string why)
        {
            if (Interlocked.Exchange(ref _verifying, 1) == 1) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(DynamicLightingSwitch.SettleMs);
                    _verified = true;
                    if (WantsSwitchOff())
                    {
                        // The first apply may have reached a chip Windows still drove: keep the effect again too.
                        lock (_gate) _applied = null;
                        WriteNow($"{why}, sent again after the Dynamic Lighting switch", user: true);
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Lighting] sending the lights again after the Dynamic Lighting switch failed: {ex.Message}"); }
                finally { Interlocked.Exchange(ref _verifying, 0); }
            });
        }
    }
}
