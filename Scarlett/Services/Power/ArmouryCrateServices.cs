using System;
using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Turns Armoury Crate's background services off (Scarlett power control) or back on (Armoury Crate control).
    /// Changing services needs admin rights, so this runs one elevated PowerShell command (one admin prompt).
    /// </summary>
    public static class ArmouryCrateServices
    {
        // The services that apply Armoury Crate's operating modes and power limits.
        private static string[] Services => ArmouryCrateScripts.Services;

        /// <summary>True when Armoury Crate's mode service is running.</summary>
        public static bool Running
        {
            get
            {
                try
                {
                    using var sc = new ServiceController(Services[0]);
                    return sc.Status == ServiceControllerStatus.Running;
                }
                catch { return false; }
            }
        }

        /// <summary>True when Armoury Crate's services are on this PC (it can be removed, usually for G-Helper).</summary>
        public static bool Installed
        {
            get
            {
                foreach (var name in Services)
                {
                    try
                    {
                        using var sc = new ServiceController(name);
                        _ = sc.Status;
                        return true;
                    }
                    catch { } // not installed
                }
                return false;
            }
        }

        /// <summary>
        /// With Scarlett in control, why Armoury Crate is no longer switched off, or null when it still is. Other tools
        /// switch it back on behind Scarlett's back (Winhanced's uninstaller does, for one): then both fight over power
        /// limits, and the Command Center button opens ASUS's widget again. Scarlett's handoff keeps its own widget in the
        /// slot whenever Armoury Crate is off, so Armoury Crate's widget there means something else put it back.
        /// </summary>
        public static string? TakenBackReason()
        {
            try
            {
                foreach (var name in Services)
                {
                    using var sc = new ServiceController(name);
                    ServiceControllerStatus status;
                    ServiceStartMode start;
                    try { status = sc.Status; start = sc.StartType; }
                    catch (InvalidOperationException) { continue; } // not installed
                    if (status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)) return $"{name} is running";
                    if (start != ServiceStartMode.Disabled) return $"{name} is set to start ({start})";
                }
                using var config = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\GamingConfiguration");
                if (config?.GetValue("OEMGameBarWidget") is string slot
                    && string.Equals(slot, ArmouryCrateWidget, StringComparison.OrdinalIgnoreCase) && WidgetInstalled)
                    return "the Command Center button opens Armoury Crate's widget";
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Armoury Crate check failed: {ex.Message}");
            }
            return null;
        }

        /// <summary>
        /// The counterpart of <see cref="TakenBackReason"/>: true when both services are installed, disabled and stopped,
        /// the way Scarlett's handoff leaves them. Read without admin rights; false when anything can't be read.
        /// </summary>
        public static bool SwitchedOff()
        {
            try
            {
                var states = Services.Select(name =>
                {
                    using var sc = new ServiceController(name);
                    try { return new OemServiceState(name, true, sc.StartType == ServiceStartMode.Disabled, sc.Status == ServiceControllerStatus.Stopped); }
                    catch (InvalidOperationException) { return new OemServiceState(name, false, false, false); } // not installed
                }).ToArray();
                return UnfinishedSwitch.OemSwitchedOff(states);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Armoury Crate check failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>True when Scarlett's Game Bar widget is installed for this user.</summary>
        private static bool WidgetInstalled
        {
            get
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Families\" + WidgetFamily);
                return key != null && key.SubKeyCount > 0;
            }
        }

        /// <summary>Scarlett's Game Bar widget package (same publisher as Scarlett).</summary>
        public static string WidgetFamily
        {
            get
            {
                try { return "Rage212.ScarlettWidget_" + Windows.ApplicationModel.Package.Current.Id.PublisherId; }
                catch { return "Rage212.ScarlettWidget_mt2c4tj1hzty2"; }
            }
        }

        /// <summary>Game Bar link that opens Scarlett's Command Center widget.</summary>
        public static string WidgetUri => $"ms-gamebar:activate/{WidgetFamily}_App_CommandCenter";

        private const string ArmouryCrateWidget = "B9ECED6F.ASUSCommandCenter_qmba6cd70vzyy";
        private const string GamingKey = @"HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\GamingConfiguration";
        private const string SaveKey = @"HKLM:\SOFTWARE\Scarlett";

        /// <summary>
        /// The device widget slot left of Home in Game Bar is the OEMGameBarWidget setting. Scarlett's widget goes there
        /// (remembering what was there) unless the maker's software gets the device back, which puts that back.
        /// </summary>
        /// <param name="makersWidget">What goes back in the slot when nothing was remembered: the maker's own widget,
        /// or null to leave the slot empty (a device whose maker has none).</param>
        internal static string SlotScript(bool scarlett, string? makersWidget = ArmouryCrateWidget) => scarlett
            ? $"if (Get-AppxPackage ScarlettWidget) {{ $cur = (Get-ItemProperty '{GamingKey}').OEMGameBarWidget; " +
              $"if ($cur -and $cur -ne '{WidgetFamily}') {{ New-Item '{SaveKey}' -Force | Out-Null; Set-ItemProperty '{SaveKey}' SavedOEMGameBarWidget $cur }}; " +
              $"Set-ItemProperty '{GamingKey}' OEMGameBarWidget '{WidgetFamily}' }}"
            : $"$saved = (Get-ItemProperty '{SaveKey}' -ErrorAction SilentlyContinue).SavedOEMGameBarWidget; " +
              (makersWidget != null
                  ? $"if (-not $saved) {{ $saved = '{makersWidget}' }}; Set-ItemProperty '{GamingKey}' OEMGameBarWidget $saved"
                  : $"if ($saved) {{ Set-ItemProperty '{GamingKey}' OEMGameBarWidget $saved }} else {{ Remove-ItemProperty '{GamingKey}' OEMGameBarWidget -ErrorAction SilentlyContinue }}");

        /// <param name="enabled">Armoury Crate's services on (it gets the device) or off.</param>
        /// <param name="scarlettWidget">Scarlett's widget goes in Game Bar's device slot; otherwise what was there before
        /// goes back. Only Armoury Crate getting the device should put its widget back: with its services off (Scarlett,
        /// G-Helper or Handheld Companion in control) that widget is dead, while Scarlett's shows who is.</param>
        /// <param name="others">What switches the third-party apps off, or the one that gets the device on
        /// (<see cref="ControlSoftware"/>). Runs after Armoury Crate's own change, inside the same rollback.</param>
        internal static string ChangeScript(bool enabled, bool scarlettWidget, string others = "") =>
            ArmouryCrateScripts.ChangeScript(enabled, SlotScript(scarlettWidget), others);

        /// <param name="onStep">Gets each progress marker the handoff writes (see <see cref="RunElevatedAsync"/>).</param>
        public static Task<bool> SetEnabledAsync(bool enabled) => SetEnabledAsync(enabled, scarlettWidget: !enabled);

        public static Task<bool> SetEnabledAsync(bool enabled, bool scarlettWidget, string others = "", Action<string>? onStep = null)
        {
            DebugLogger.Log($"[Power] {(enabled ? "re-enabling" : "stopping")} Armoury Crate services{(others.Length > 0 ? ", switching other device control software" : "")}");
            return RunElevatedAsync(ChangeScript(enabled, scarlettWidget, others), onStep);
        }

        // Where the handoff leaves its progress markers (under HKLM).
        private const string StepKey = @"SOFTWARE\Scarlett", StepValue = "ControlSwitchStep";

        /// <summary>
        /// Run a PowerShell script as administrator (one admin prompt). True when it ran and exited with 0.
        /// The script can call <c>Step 'name'</c> as it goes, and each marker reaches <paramref name="onStep"/> while it
        /// runs, starting with "approved" once the prompt is answered. An elevated process has no easy way to talk back,
        /// so the marker goes into HKLM\SOFTWARE\Scarlett: only an administrator can write there, and anyone can read it.
        /// A random number tags this run's markers, so one left from an earlier handoff is never taken for this one's.
        /// </summary>
        internal static async Task<bool> RunElevatedAsync(string script, Action<string>? onStep = null)
        {
            string nonce = Random.Shared.NextInt64(1, long.MaxValue).ToString(CultureInfo.InvariantCulture);
            string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(StepPrologue(nonce) + script));
            try
            {
                // Off the UI thread: Process.Start doesn't return until the admin prompt is answered, and pumps messages
                // meanwhile, so the caller's handler (a controller press) would still be running under the prompt.
                using var process = await Task.Run(() => Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encoded)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                }));
                if (process == null) return false;
                if (onStep == null) await process.WaitForExitAsync();
                else await WatchStepsAsync(process, nonce, onStep);
                DebugLogger.Log($"[Power] device control handoff exited with {process.ExitCode}");
                return process.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                DebugLogger.Log($"[Power] could not start the elevated handoff ({ex.NativeErrorCode})");
                return false;
            }
        }

        /// <summary>
        /// Defines Step for the script and marks the prompt as answered. A marker must never fail the handoff, so Step
        /// swallows its own errors (the scripts set $ErrorActionPreference = 'Stop').
        /// </summary>
        private static string StepPrologue(string nonce) => $$"""
            function Step($s) {
                try {
                    if (-not (Test-Path 'HKLM:\{{StepKey}}')) { New-Item 'HKLM:\{{StepKey}}' -Force -ErrorAction Stop | Out-Null }
                    Set-ItemProperty 'HKLM:\{{StepKey}}' {{StepValue}} "{{nonce}} $s" -ErrorAction Stop
                } catch { }
            }
            Step 'approved'

            """;

        /// <summary>
        /// Until the handoff exits: read its marker about every 150 ms and pass on each new one from this run, then read
        /// once more after it exited. A marker replaced between two reads is missed; the caller reports its step anyway.
        /// </summary>
        private static async Task WatchStepsAsync(Process process, string nonce, Action<string> onStep)
        {
            string prefix = nonce + " ";
            string? last = null;
            var exited = process.WaitForExitAsync();
            while (true)
            {
                bool done = exited.IsCompleted;
                if (ReadStep() is { } marker && marker != last && marker.StartsWith(prefix, StringComparison.Ordinal))
                {
                    last = marker;
                    try { onStep(marker.Substring(prefix.Length)); }
                    catch (Exception ex) { DebugLogger.Log($"[Power] reporting a handoff step failed: {ex.Message}"); }
                }
                if (done) break;
                await Task.WhenAny(exited, Task.Delay(150));
            }
            await exited;
        }

        private static string? ReadStep()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(StepKey);
                return key?.GetValue(StepValue) as string;
            }
            catch { return null; }
        }
    }
}
