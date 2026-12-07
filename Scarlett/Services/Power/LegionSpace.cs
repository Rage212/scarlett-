using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.ServiceProcess;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Turns Legion Space's background pieces off (Scarlett power control) or back on (Legion Space control), the way
    /// Handheld Companion does for the Legion Go (its LegionSpaceWatcher: the same service and process names), in one
    /// elevated PowerShell command (one admin prompt), like <see cref="ArmouryCrateServices"/>.
    ///
    /// Taking over also installs Scarlett's power helper. Lenovo's firmware interface refuses callers that aren't
    /// elevated, and Scarlett isn't, so the helper is a scheduled task that runs elevated, without a prompt, each time
    /// Scarlett asks: the way Handheld Companion and Lenovo Legion Toolkit get their own admin rights at sign-in.
    /// It does exactly two things: set a power limit inside this model's range, or set one of Lenovo's own modes.
    ///   request  %LocalAppData%\Packages\(Scarlett)\LocalState\legion-power-request.txt   "id watts 15" / "id mode 2"
    ///   answer   HKLM\SOFTWARE\Scarlett, LegionPowerResult                                "id ok …" / "id error …"
    /// The answer goes to the registry because only an administrator can write there: an elevated task must never
    /// write to a path an ordinary program could have redirected.
    /// </summary>
    internal static class LegionSpace
    {
        private static string[] Services => LegionScripts.Services;
        private static string[] Processes => LegionScripts.Processes;

        internal const string HelperTask = LegionScripts.HelperTask;
        internal const string RequestFile = LegionScripts.RequestFile;
        internal const string ResultKey = LegionScripts.ResultKey, ResultValue = LegionScripts.ResultValue;

        /// <summary>
        /// With Scarlett in control, why Legion Space is no longer switched off (or Scarlett's helper is gone), or null
        /// when everything is as Scarlett left it.
        /// </summary>
        internal static string? TakenBackReason(bool helperNeeded)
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
                foreach (var name in Processes)
                {
                    var running = Process.GetProcessesByName(name);
                    foreach (var process in running) process.Dispose();
                    if (running.Length > 0) return $"{name} is running";
                }
                if (helperNeeded && !HelperInstalled) return "Scarlett's power helper is not installed";
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Legion Space check failed: {ex.Message}");
            }
            return null;
        }

        /// <summary>True when Legion Space's service is on this PC.</summary>
        internal static bool Installed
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

        /// <summary>True when Legion Space's service or one of its programs is running.</summary>
        internal static bool Running
        {
            get
            {
                try
                {
                    foreach (var name in Services)
                    {
                        try
                        {
                            using var sc = new ServiceController(name);
                            if (sc.Status == ServiceControllerStatus.Running) return true;
                        }
                        catch (InvalidOperationException) { } // not installed
                    }
                    foreach (var name in Processes)
                    {
                        var running = Process.GetProcessesByName(name);
                        foreach (var process in running) process.Dispose();
                        if (running.Length > 0) return true;
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Power] Legion Space check failed: {ex.Message}"); }
                return false;
            }
        }

        /// <summary>True when the helper task is registered (or that can't be told).</summary>
        internal static bool HelperInstalled
        {
            get
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\" + HelperTask);
                    return key != null;
                }
                catch { return true; }
            }
        }

        /// <param name="onStep">Gets each progress marker the handoff writes (see <see cref="ArmouryCrateServices.RunElevatedAsync"/>).
        /// The markers go around <see cref="LegionScripts.ChangeScript"/>: one before it for Legion Space, and one at the
        /// start of the Game Bar slot change it runs last.</param>
        internal static Task<bool> SetEnabledAsync(bool enabled, string requestPath, LegionModel model, Action<string>? onStep = null)
        {
            string helperPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Scarlett", "legion-power.ps1");
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            DebugLogger.Log($"[Power] {(enabled ? "re-enabling" : "stopping")} Legion Space services (helper for {user} at {helperPath})");
            string change = LegionScripts.ChangeScript(enabled, user, helperPath,
                LegionScripts.HelperScript(requestPath, LegionModel.MinWatts, model.MaxWatts),
                "Step 'widget'; " + ArmouryCrateServices.SlotScript(!enabled, makersWidget: null));
            return ArmouryCrateServices.RunElevatedAsync($"Step '{(enabled ? "maker-on" : "maker-off")}'\n" + change, onStep);
        }
    }
}
