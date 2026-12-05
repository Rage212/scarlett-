using System;
using Microsoft.Win32;
using System.Diagnostics;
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
        private static readonly string[] Services = { "ArmouryCrateSEService", "ArmouryCrateControlInterface" };
        private static readonly string[] Processes = { "ArmouryCrateSE", "ArmouryCrateSE.Service", "ArmouryCrateSE.UserSessionHelper" };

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

        /// <summary>
        /// With Scarlett in control, why Armoury Crate is no longer switched off, or null when it still is. Other tools
        /// switch it back on behind Scarlett's back (Winhanced's uninstaller does, for one): then both fight over power
        /// limits, and the Command Center button opens ASUS's widget again.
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
        /// The device widget slot left of Home in Game Bar is the OEMGameBarWidget setting. Scarlett control puts
        /// Scarlett's widget there (remembering what was there); turning it off puts that back.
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

        internal static string ChangeScript(bool enabled)
        {
            var names = string.Join(",", Services.Select(s => $"'{s}'"));
            var processes = string.Join(",", Processes.Select(p => $"'{p}'"));
            return $$"""
                $ErrorActionPreference = 'Stop'
                $services = @(Get-Service -Name @({{names}}) -ErrorAction SilentlyContinue)
                $before = @($services | ForEach-Object {
                    [pscustomobject]@{ Name = $_.Name; Startup = $_.StartType; WasRunning = $_.Status -eq 'Running' }
                })
                $enable = {{(enabled ? "$true" : "$false")}}
                try {
                    foreach ($service in $services) {
                        if ($enable) {
                            Set-Service -Name $service.Name -StartupType Automatic
                            Start-Service -Name $service.Name
                            $service.WaitForStatus('Running', [TimeSpan]::FromSeconds(10))
                        } else {
                            # Disable first so the service can't restart while it's being stopped.
                            Set-Service -Name $service.Name -StartupType Disabled
                            Stop-Service -Name $service.Name -Force -NoWait -ErrorAction SilentlyContinue
                            try { $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(15)) }
                            catch {
                                # Armoury Crate's service can hang in "stopping", typically right after it started:
                                # end its process, which completes the stop.
                                $id = (Get-CimInstance Win32_Service -Filter "Name='$($service.Name)'").ProcessId
                                if ($id) { Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }
                                $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(10))
                            }
                        }
                    }
                    if (-not $enable) {
                        Get-Process -Name @({{processes}}) -ErrorAction SilentlyContinue |
                            Stop-Process -Force -ErrorAction SilentlyContinue
                    }
                    {{SlotScript(!enabled)}}
                } catch {
                    foreach ($service in $before) {
                        try {
                            Set-Service -Name $service.Name -StartupType $service.Startup
                            if ($service.WasRunning) { Start-Service -Name $service.Name }
                            else { Stop-Service -Name $service.Name -Force }
                        } catch { }
                    }
                    exit 1
                }
                # Game Bar may be closed already. Its refresh can't change the result of the handoff.
                Get-Process -Name GameBar -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                exit 0
                """;
        }

        public static Task<bool> SetEnabledAsync(bool enabled)
        {
            DebugLogger.Log($"[Power] {(enabled ? "re-enabling" : "stopping")} Armoury Crate services");
            return RunElevatedAsync(ChangeScript(enabled));
        }

        /// <summary>Run a PowerShell script as administrator (one admin prompt). True when it ran and exited with 0.</summary>
        internal static async Task<bool> RunElevatedAsync(string script)
        {
            string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            try
            {
                using var process = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encoded)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
                if (process == null) return false;
                await process.WaitForExitAsync();
                DebugLogger.Log($"[Power] device control handoff exited with {process.ExitCode}");
                return process.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                DebugLogger.Log($"[Power] could not start the elevated handoff ({ex.NativeErrorCode})");
                return false;
            }
        }
    }
}
