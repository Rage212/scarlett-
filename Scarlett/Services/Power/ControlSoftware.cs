using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// One known device control app as found on this PC. <paramref name="Maker"/>: the device maker's own software
    /// (Armoury Crate, Legion Space), which the device's <see cref="IPowerBackend"/> switches. <paramref name="Scripted"/>:
    /// Scarlett can switch the app off and back on itself; an app that isn't has to be closed by the player.
    /// <paramref name="Off"/>: installed but switched off (its services are disabled), so it won't start by itself. Only
    /// looked at for the maker's own.
    /// </summary>
    internal readonly record struct ControlAppState(string Id, string Name, bool Installed, bool Running, bool Scripted, bool Maker = false, bool Off = false);

    /// <summary>What a device control app acts on. Lighting: the Ally's stick lights (see <see cref="ControlSoftware.LightingHeldBy"/>).</summary>
    [Flags] public enum ControlResource { None = 0, Power = 1, Controller = 2, Buttons = 4, Lighting = 8 }

    /// <summary>Two or more running parties act on the same thing. Apps: their display names, "Scarlett" first when it is in control.</summary>
    internal readonly record struct ControlConflict(ControlResource Resource, IReadOnlyList<string> Apps);

    /// <summary>
    /// Who has the device and who else is at it. <paramref name="Scarlett"/>: Scarlett is in control.
    /// <paramref name="Owner"/>: the app in control when Scarlett isn't, or the one the device goes back to.
    /// <paramref name="AlsoRunning"/>: every running control app that is not the one in control (under Scarlett control:
    /// every running one). <paramref name="Conflicts"/>: in the order Power, Controller, Buttons. <paramref name="Kept"/>:
    /// the apps in AlsoRunning the user chose to keep running beside whatever is in control; their conflicts still count
    /// (they are real), but switches leave them alone.
    /// </summary>
    internal sealed record ControlStatus(bool Scarlett, ControlAppState Owner, IReadOnlyList<ControlAppState> AlsoRunning,
        IReadOnlyList<ControlConflict> Conflicts, IReadOnlyList<ControlAppState> Kept)
    {
        /// <summary>
        /// One line for the log, which also tells two statuses apart: everything the record's own equality misses
        /// (it compares the lists by reference) is in it.
        /// </summary>
        public string Describe()
        {
            var text = new System.Text.StringBuilder(Scarlett ? $"Scarlett in control (hands back to {Owner.Name})" : $"{Owner.Name} in control");
            if (!Scarlett && !Owner.Running) text.Append(Owner.Off ? " (switched off)" : " (not running)");
            if (AlsoRunning.Count > 0) text.Append("; also running: ").Append(string.Join(", ", AlsoRunning.Select(app => app.Name)));
            if (Kept.Count > 0) text.Append("; kept: ").Append(string.Join(", ", Kept.Select(app => app.Name)));
            foreach (var conflict in Conflicts) text.Append("; ").Append(conflict.Resource).Append(": ").Append(string.Join(" + ", conflict.Apps));
            return text.ToString();
        }
    }

    /// <summary>
    /// The steps of a switch of control, shown while it runs because it can take a while (services stop slowly).
    /// In the order a switch goes through them. Public because PowerService's public switch methods report it.
    /// </summary>
    public enum ControlSwitchStep { Approve, MakerOff, GHelperOff, MakerOn, GHelperOn, Widget, Controls, Finish }

    /// <summary>
    /// Which software has the device's hardware (power limits, built-in controls, the maker's buttons) when Scarlett
    /// doesn't, and what Scarlett can hand it to. Only one should run: two of them fight over power limits, and each
    /// rewrites the controller's mode and button mapping. Free of Windows calls so it can be tested.
    /// </summary>
    internal static class ControlSoftware
    {
        public const string ArmouryCrate = "armoury-crate", LegionSpace = "legion-space", MsiCenterM = "msi-center-m";
        public const string GHelper = "g-helper", HandheldCompanion = "handheld-companion", ClawTweaks = "claw-tweaks";

        /// <summary>
        /// The app that has the device, or that gets it when Scarlett hands it back. The one Scarlett last handed the
        /// device to (or took it from) wins while it runs, so an app started beside it (G-Helper for fans or lighting)
        /// doesn't take its place. Otherwise an app that is running, a third-party one first (people run it in place of
        /// the maker's); then the remembered one, if it is still there; then the maker's.
        /// </summary>
        /// <remarks>
        /// An app the user keeps running beside the one in control (<paramref name="kept"/>) is not taken for it: it
        /// comes after the remembered one, and has the device only when nothing else can (the maker's software removed).
        /// </remarks>
        public static ControlAppState Owner(IReadOnlyList<ControlAppState> apps, string? remembered, IReadOnlyCollection<string>? kept = null)
        {
            // Claw Tweaks needs MSI components to remain available; its helper owns hardware while it runs.
            foreach (var app in apps) if (app.Running && app.Id == ClawTweaks) return app;
            foreach (var app in apps) if (app.Running && app.Id == remembered) return app;
            foreach (var app in apps) if (app.Running && !app.Maker && !IsKept(app, kept)) return app;
            foreach (var app in apps) if (app.Running && app.Maker) return app;
            foreach (var app in apps) if (app.Id == remembered && app.Installed) return app;
            foreach (var app in apps) if (app.Running) return app;
            foreach (var app in apps) if (app.Maker) return app;
            return apps[0];
        }

        /// <summary>
        /// Nothing controls the device: Scarlett doesn't, and the maker's software, which would, is switched off. Deleting
        /// Scarlett while it had the device leaves it so, and Scarlett installed again knows nothing of it. Said instead of
        /// "in control"; only choosing the maker's software turns it on, since the player may have turned it off on purpose.
        /// </summary>
        public static bool NothingInControl(ControlStatus status) =>
            !status.Scarlett && status.Owner is { Maker: true, Off: true, Running: false };

        /// <summary>The maker's own software can't be kept beside something else: it is what is in control or off.</summary>
        public static bool CanKeep(ControlAppState app) => !app.Maker && app.Id != ClawTweaks;

        /// <summary>Whether the user keeps this app running beside whatever is in control (never the maker's own).</summary>
        public static bool IsKept(ControlAppState app, IReadOnlyCollection<string>? kept) =>
            CanKeep(app) && kept != null && kept.Contains(app.Id);

        /// <summary>Kept, and not what a switch hands the device to: a switch leaves the app alone.</summary>
        private static bool LeftAlone(ControlAppState app, string? target, IReadOnlyCollection<string>? kept) =>
            app.Id != target && IsKept(app, kept);

        /// <summary>
        /// What an app acts on while it runs. The maker's software and Handheld Companion take everything; G-Helper
        /// sets power, the maker's buttons and the lighting, and the controller unless its mode leaves it alone
        /// (<paramref name="gHelperControllerMode"/>, null when unknown).
        /// </summary>
        public static ControlResource Claims(ControlAppState app, int? gHelperControllerMode) =>
            app.Id == GHelper
                ? ControlResource.Power | ControlResource.Buttons | ControlResource.Lighting
                  | (GHelperScripts.ClaimsController(gHelperControllerMode) ? ControlResource.Controller : ControlResource.None)
                : All;

        /// <summary>Everything: what Scarlett acts on when it is in control (the lighting only once the user set it).</summary>
        public const ControlResource All = ControlResource.Power | ControlResource.Controller | ControlResource.Buttons | ControlResource.Lighting;

        // Lighting is never a conflict: Scarlett leaves the lights to any other app that sets them (LightingHeldBy)
        // instead of writing beside it, so there is nothing to warn about.
        private static readonly ControlResource[] Resources = { ControlResource.Power, ControlResource.Controller, ControlResource.Buttons };

        /// <summary>
        /// The app that has the device's lighting, or null when Scarlett may set it: Scarlett is in control and no app
        /// running beside it sets the lights too. Every control app does (G-Helper is often kept running for exactly
        /// that), so Scarlett never writes the lights against another app: it leaves them, and says who has them.
        /// Not in control: the app that has the device, running or not, since it is what sets them when it runs.
        /// </summary>
        public static ControlAppState? LightingHeldBy(ControlStatus status, int? gHelperControllerMode)
        {
            if (!status.Scarlett) return status.Owner;
            foreach (var app in status.AlsoRunning)
                if ((Claims(app, gHelperControllerMode) & ControlResource.Lighting) != 0) return app;
            return null;
        }

        /// <summary>
        /// Who is in control, what else runs, and where they overlap. The parties are Scarlett when it is in control and
        /// every app that runs; each thing two or more of them act on is a conflict, its parties listed with the one in
        /// control first (Scarlett, or the owner) and the rest in the order of <paramref name="apps"/>.
        /// </summary>
        public static ControlStatus Status(bool scarlettControl, IReadOnlyList<ControlAppState> apps, string? remembered, int? gHelperControllerMode,
            IReadOnlyCollection<string>? kept = null)
        {
            var owner = Owner(apps, remembered, kept);
            bool ownerInControl = !scarlettControl && owner.Running;
            var also = apps.Where(app => app.Running && !(ownerInControl && app.Id == owner.Id)).ToList();
            var parties = new List<(string Name, ControlResource Claims)>();
            if (scarlettControl) parties.Add(("Scarlett", All));
            else if (ownerInControl) parties.Add((owner.Name, Claims(owner, gHelperControllerMode)));
            foreach (var app in also) parties.Add((app.Name, Claims(app, gHelperControllerMode)));
            var conflicts = new List<ControlConflict>();
            foreach (var resource in Resources)
            {
                var names = parties.Where(p => (p.Claims & resource) != 0).Select(p => p.Name).ToList();
                if (names.Count >= 2) conflicts.Add(new ControlConflict(resource, names));
            }
            return new ControlStatus(scarlettControl, owner, also, conflicts, also.Where(app => IsKept(app, kept)).ToList());
        }

        /// <summary>
        /// The apps Scarlett can hand the device to, the maker's first. The maker's software is offered even when it
        /// can't be found, as long as nothing else can be: handing back must always be possible.
        /// </summary>
        public static IReadOnlyList<ControlAppState> Choices(IReadOnlyList<ControlAppState> apps)
        {
            var found = apps.Where(app => app.Installed && app.Scripted).ToList();
            return found.Count > 0 ? found : apps.Where(app => app.Maker).Take(1).ToList();
        }

        /// <summary>
        /// The app to offer to turn back on as Scarlett closes: the one the device goes back to
        /// (<paramref name="target"/>), while Scarlett has the device and that app is off. Null when there is nothing to
        /// offer: another app has the device, it runs anyway, it was removed, or Scarlett can't start it.
        /// </summary>
        public static ControlAppState? BackOnClose(bool scarlettControl, bool supported, IReadOnlyList<ControlAppState> apps, string target)
        {
            if (!scarlettControl || !supported) return null;
            foreach (var app in apps) if (app.Id == target) return app is { Installed: true, Scripted: true, Running: false } ? app : null;
            return null;
        }

        /// <summary>
        /// The apps first-run setup's Device control page offers beside Scarlett: the ones Settings lists
        /// (<see cref="Choices"/>), then <paramref name="owner"/> (<see cref="Owner"/>) when it runs but isn't one of
        /// them (Handheld Companion), so the app that has the device can always be kept.
        /// </summary>
        public static IReadOnlyList<ControlAppState> SetupChoices(IReadOnlyList<ControlAppState> apps, ControlAppState owner)
        {
            var choices = Choices(apps).ToList();
            if (owner.Running && !choices.Any(app => app.Id == owner.Id)) choices.Add(owner);
            return choices;
        }

        /// <summary>
        /// The app standing in the way of a switch: one that is running, isn't what the device is being handed to, and
        /// that Scarlett can't switch off itself. One the user keeps running is left alone, so it is in nobody's way.
        /// Null when the switch can go ahead.
        /// </summary>
        public static ControlAppState? Blocking(IReadOnlyList<ControlAppState> apps, string? target, IReadOnlyCollection<string>? kept = null)
        {
            foreach (var app in apps) if (app.Running && !app.Scripted && app.Id != target && !IsKept(app, kept)) return app;
            return null;
        }

        /// <summary>With Scarlett in control: the third-party app that is running anyway (and isn't kept), or null.</summary>
        public static ControlAppState? RunningThirdParty(IReadOnlyList<ControlAppState> apps, IReadOnlyCollection<string>? kept = null)
        {
            foreach (var app in apps) if (app.Running && !app.Maker && !IsKept(app, kept)) return app;
            return null;
        }

        /// <summary>
        /// Whether the app in control handles the Library button and the controller's button mapping itself, so Scarlett
        /// leaves both to it: an app that isn't the maker's (G-Helper, Handheld Companion) has the device and runs. Under
        /// the maker's software or Scarlett, or with the app not running, Scarlett keeps them. The Command Center button
        /// isn't part of this.
        /// </summary>
        public static bool ThirdPartyHasButtons(ControlStatus status) => !status.Scarlett && !status.Owner.Maker && status.Owner.Running;

        /// <summary>
        /// Whether the maker's software (Armoury Crate) has the controller's button mapping, so Scarlett writes nothing to
        /// the controller chip: the player chose that (<paramref name="chosen"/>), and it is the app that has the device.
        /// Under Scarlett's performance control it is switched off, so Scarlett has the buttons whatever was chosen.
        /// <paramref name="seen"/>: the last status, null until the apps have been looked for; until then a player who
        /// chose it is taken at their word, so nothing is written over Armoury Crate's mapping as Scarlett starts. It
        /// doesn't have to run yet, since at sign-in it often starts after Scarlett, but it can't be switched off: then
        /// nothing would map the buttons. A status from when Scarlett still had the device says nothing about who has it
        /// now, so it counts as no: a switch to the maker's software keeps the buttons by itself until the next look.
        /// </summary>
        public static bool MakerHasButtons(bool chosen, bool scarlettControl, ControlStatus? seen) =>
            chosen && !scarlettControl && (seen == null || (!seen.Scarlett && MakerHasDevice(seen)));

        private static bool MakerHasDevice(ControlStatus status) => status.Owner.Maker && (status.Owner.Running || (status.Owner.Installed && !status.Owner.Off));

        /// <summary>
        /// What Settings → Controller says about who controls the buttons: the app that does (null: Scarlett), and whether
        /// it can be changed now. Only with the maker's software in control is there a choice: under Scarlett it is
        /// switched off, and a third-party app that runs takes the buttons itself (<see cref="ThirdPartyHasButtons"/>).
        /// </summary>
        public static (string? App, bool CanChoose) ButtonsOwner(ControlStatus status, bool chosen)
        {
            if (ThirdPartyHasButtons(status)) return (status.Owner.Name, false);
            return (MakerHasButtons(chosen, status.Scarlett, status) ? status.Owner.Name : null, !status.Scarlett && MakerHasDevice(status));
        }

        /// <summary>
        /// The progress marker of a handoff to the maker's software after which Scarlett still has time to take its own
        /// mapping off the controller: the prompt was approved, and the script waits a moment before it starts the
        /// maker's services (ArmouryCrateScripts.GiveBackPause). At the next marker they are starting, and Scarlett could
        /// write over their mapping.
        /// </summary>
        public static bool BeforeMakerStarts(string marker) => marker == "approved";

        /// <summary>
        /// Whether Scarlett should put the built-in controls back in gamepad mode (and its mapping back) when it comes to
        /// the front: it is in control and an app that runs beside it takes the controller too.
        /// </summary>
        public static bool ReassertsGamepad(ControlStatus status) =>
            status.Scarlett && status.Conflicts.Any(conflict => conflict.Resource == ControlResource.Controller);

        /// <summary>
        /// Whether a switch ends with an Ally's controls put in gamepad mode. The maker's software has a mouse mode for the
        /// desktop, and switching it off or on can leave the controls in it: Scarlett's screens then get no gamepad. Not
        /// when a third-party app gets the device (it sets the mode itself), nor when the maker's software gets the buttons
        /// too (<paramref name="givesButtons"/>): nothing may be written after it then.
        /// </summary>
        public static bool SwitchSetsGamepad(bool toScarlett, bool toMaker, bool givesButtons) => toScarlett || (toMaker && !givesButtons);

        /// <summary>
        /// Why an Ally's controls that are stuck as a mouse (<see cref="MouseMode"/>) are left so, for the log; null when
        /// Scarlett may put them back in gamepad mode. It may in first-run setup, once the player has said who controls the
        /// device, and later only where Scarlett writes no mapping (the X20): elsewhere the mapping sets the mode.
        /// </summary>
        /// <param name="setupAnswered">The Device control page of first-run setup was answered.</param>
        /// <param name="setupMakerButtons">In first-run setup the player gave the buttons to Armoury Crate.</param>
        /// <param name="writesMapping">Scarlett writes this Ally's button mapping.</param>
        /// <param name="appHasMapping">Another app has the controller's mapping.</param>
        public static string? MouseModeLeftAlone(bool setupDone, bool setupAnswered, bool setupMakerButtons, bool writesMapping,
            bool appHasMapping, bool safeStart, bool switching, bool inFront) =>
            safeStart ? "a safe start"
            : !inFront ? "Scarlett isn't in front"
            : switching ? "a switch of control is under way"
            : appHasMapping || (!setupDone && setupMakerButtons) ? "another app has the buttons"
            : !setupDone ? (setupAnswered ? null : "setup hasn't been told who controls the device yet")
            : writesMapping ? "Scarlett's button mapping sets the mode here"
            : null;

        /// <summary>
        /// The steps a switch of the device to <paramref name="target"/> (null = Scarlett) goes through, in order. It
        /// mirrors what the handoff does: the maker's software and G-Helper are switched off whenever they are on this PC
        /// and aren't the target, because either could have been started since. <paramref name="allyControls"/>: the
        /// device is an Ally, whose controls G-Helper may have left in mouse mode.
        /// </summary>
        /// <remarks>An app the user keeps running (<paramref name="kept"/>) is left alone unless it is the target: no step.</remarks>
        public static IReadOnlyList<ControlSwitchStep> Steps(IReadOnlyList<ControlAppState> apps, string? target, bool allyControls,
            IReadOnlyCollection<string>? kept = null)
        {
            var steps = new List<ControlSwitchStep> { ControlSwitchStep.Approve };
            ControlAppState? maker = null, gHelper = null;
            foreach (var app in apps)
            {
                if (app.Maker && maker == null) maker = app;
                if (app.Id == GHelper && !LeftAlone(app, target, kept)) gHelper = app;
            }
            bool toMaker = maker is { } m && m.Id == target;
            bool toGHelper = target == GHelper;
            if (maker is { Installed: true } && !toMaker) steps.Add(ControlSwitchStep.MakerOff);
            if (gHelper is { Installed: true } && !toGHelper) steps.Add(ControlSwitchStep.GHelperOff);
            if (toMaker) steps.Add(ControlSwitchStep.MakerOn);
            if (toGHelper) steps.Add(ControlSwitchStep.GHelperOn);
            steps.Add(ControlSwitchStep.Widget);
            if (gHelper is { Running: true } && !toGHelper && allyControls) steps.Add(ControlSwitchStep.Controls);
            steps.Add(ControlSwitchStep.Finish);
            return steps;
        }

        /// <summary>
        /// The part of the handoff that switches the third-party apps (the maker's software is the backend's): G-Helper on
        /// when it is the target, otherwise off when it is on this PC, unless the user keeps it running (its startup task
        /// is left alone too). EndsGHelper: a running G-Helper is ended, so an Ally's controls need resetting after.
        /// </summary>
        public static (string Script, bool EndsGHelper) OthersScript(IReadOnlyList<ControlAppState> apps, string? target, string? sid,
            IReadOnlyCollection<string>? kept = null)
        {
            var scripts = new List<string>();
            bool endsGHelper = false;
            foreach (var app in apps)
            {
                if (app.Id != GHelper) continue;
                if (app.Id == target) scripts.Add(GHelperScripts.On(sid));
                else if (app.Installed && !IsKept(app, kept)) { scripts.Add(GHelperScripts.Off(sid)); endsGHelper = app.Running; }
            }
            return (string.Join("\n", scripts), endsGHelper);
        }

        /// <summary>
        /// The step a marker from the elevated handoff stands for (ArmouryCrateServices.RunElevatedAsync), or null for
        /// one that isn't a step ("approved" only says the admin prompt was answered, and anything unknown is ignored).
        /// </summary>
        public static ControlSwitchStep? StepFor(string? marker) => marker switch
        {
            "maker-off" => ControlSwitchStep.MakerOff,
            "maker-on" => ControlSwitchStep.MakerOn,
            "g-helper-off" => ControlSwitchStep.GHelperOff,
            "g-helper-on" => ControlSwitchStep.GHelperOn,
            "widget" => ControlSwitchStep.Widget,
            _ => null,
        };
    }

    /// <summary>
    /// G-Helper (github.com/seerge/g-helper), the usual replacement for Armoury Crate on ASUS devices. It is one portable
    /// GHelper.exe that runs from wherever it was unpacked; its "Run on startup" is a scheduled task named GHelper_(user
    /// SID), plain GHelper in older versions (its Startup.cs). Switching it off disables that task and ends the process;
    /// switching it on enables and starts the task. Its settings are %AppData%\GHelper\config.json (its AppConfig.cs).
    /// </summary>
    internal static class GHelperScripts
    {
        public const string ProcessName = "GHelper";
        private const string LegacyTask = "GHelper";

        /// <summary>The startup task's name for a user, or null for anything that isn't a SID (it goes into a script).</summary>
        public static string? UserTask(string? sid) =>
            sid != null && Regex.IsMatch(sid, @"^S-1-[0-9-]{1,180}$") ? LegacyTask + "_" + sid : null;

        public static string[] TaskNames(string? sid) =>
            UserTask(sid) is { } user ? new[] { user, LegacyTask } : new[] { LegacyTask };

        private static string Tasks(string? sid) =>
            $"$ghTasks = @(Get-ScheduledTask -TaskPath '\\' -ErrorAction SilentlyContinue | Where-Object {{ @({string.Join(",", TaskNames(sid).Select(n => $"'{n}'"))}) -contains $_.TaskName }})";

        /// <summary>
        /// Runs inside the elevated handoff: G-Helper no longer starts at sign-in, and stops now. Step is the handoff's
        /// progress marker (ArmouryCrateServices.RunElevatedAsync defines it).
        /// </summary>
        public static string Off(string? sid) => string.Join("\n",
            "Step 'g-helper-off'",
            Tasks(sid),
            "$ghTasks | Disable-ScheduledTask -ErrorAction SilentlyContinue | Out-Null",
            $"Get-Process -Name {ProcessName} -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue");

        /// <summary>
        /// Runs inside the elevated handoff: G-Helper starts at sign-in again, and now, through its own task (so with
        /// the rights the task was registered with, never the handoff's). Without a task Scarlett starts it afterwards,
        /// unelevated (ControlApps.StartGHelperAsync).
        /// </summary>
        public static string On(string? sid) => string.Join("\n",
            "Step 'g-helper-on'",
            Tasks(sid),
            "$ghTasks | Enable-ScheduledTask -ErrorAction SilentlyContinue | Out-Null",
            $"if (-not (Get-Process -Name {ProcessName} -ErrorAction SilentlyContinue)) {{ $ghTasks | Select-Object -First 1 | Start-ScheduledTask -ErrorAction SilentlyContinue }}");

        /// <summary>G-Helper's controller modes (its AllyControl.cs): what it does to an Ally's built-in controls.</summary>
        public const int ModeSkip = -1, ModeAuto = 0, ModeGamepad = 1, ModeWasd = 2, ModeMouse = 3;

        /// <summary>
        /// G-Helper's controller mode, read from its config.json. A config without the setting is Auto, G-Helper's
        /// default; null when the config can't be read or the setting isn't a number.
        /// </summary>
        public static int? ControllerMode(string? configJson)
        {
            if (string.IsNullOrWhiteSpace(configJson)) return null;
            try
            {
                using var doc = JsonDocument.Parse(configJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                if (!doc.RootElement.TryGetProperty("controller_mode", out var mode)) return ModeAuto;
                return mode.ValueKind == JsonValueKind.Number && mode.TryGetInt32(out int value) ? value : null;
            }
            catch (JsonException) { return null; }
        }

        /// <summary>
        /// Whether G-Helper's controller mode is Auto. In Auto it puts an Ally's controls in mouse mode whenever no game
        /// is rendering (its AllyControl.cs: no frame rate, or the GPU under 15%), which includes Scarlett's own screens:
        /// the built-in gamepad then stops reaching Scarlett. A config that can't be read doesn't count.
        /// </summary>
        public static bool ControllerModeAuto(string? configJson) => ControllerMode(configJson) == ModeAuto;

        /// <summary>
        /// Whether G-Helper takes the built-in controller in this mode. Only Gamepad (what Scarlett wants anyway) and
        /// Skip leave it alone; Auto, WASD and Mouse rewrite its mode, and so might a mode Scarlett doesn't know.
        /// </summary>
        public static bool ClaimsController(int? mode) => mode is not (ModeGamepad or ModeSkip);
    }
}
