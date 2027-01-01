using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Finds the device control software on this PC (<see cref="ControlSoftware"/> decides what it means): the maker's
    /// own for this device, and the third-party apps people run in its place. Looking takes a few tens of milliseconds
    /// (services, processes, registry), so it happens off the UI thread and everything else reads the last result.
    /// </summary>
    internal static class ControlApps
    {
        /// <summary>One look: the apps, and G-Helper's controller mode while it runs (null otherwise or when unreadable).</summary>
        private sealed record Snapshot(ControlAppState[] Apps, int? GHelperControllerMode);

        private static volatile Snapshot? _last;

        private static bool Legion => PowerService.Backend is LegionPower;
        private static bool Claw => PowerService.Backend is ClawExPower;

        /// <summary>The last look (the maker's software alone until the first one). Never blocks.</summary>
        public static ControlAppState[] Current => _last?.Apps ?? new[] { MakerUnknown() };

        /// <summary>The apps have been looked for at least once, so <see cref="Current"/> is what is on this PC.</summary>
        public static bool Looked => _last != null;

        /// <summary>G-Helper's controller mode from the last look, while it runs (<see cref="GHelperScripts.ControllerMode"/>). Never blocks.</summary>
        public static int? GHelperControllerMode => _last?.GHelperControllerMode;

        /// <summary>After every look, on the thread that looked.</summary>
        public static event Action? Refreshed;

        public static Task<ControlAppState[]> RefreshAsync() => Task.Run(() => Refresh());

        /// <summary>Look again. Not on the UI thread.</summary>
        public static ControlAppState[] Refresh()
        {
            ControlAppState[] apps;
            int? gHelperMode = null;
            try
            {
                apps = Claw ? new[] { ClawState(), ClawTweaksState(), HandheldCompanionState() } : Legion
                    ? new[] { LegionSpaceState(), HandheldCompanionState() }
                    : PowerService.Backend != null
                        ? new[] { ArmouryCrateState(), GHelperState(), HandheldCompanionState() }
                        : new[] { ArmouryCrateState() };
                // Read while it runs: it decides whether G-Helper takes the controller (ControlSoftware.Claims).
                if (apps.Any(app => app.Id == ControlSoftware.GHelper && app.Running)) gHelperMode = ReadGHelperControllerMode();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] looking for device control software failed: {ex.Message}");
                return Current;
            }
            string summary = string.Join(", ", apps.Where(a => a.Installed || a.Running).Select(a => a.Name + (a.Running ? " (running)" : "")));
            if (summary != _summary) DebugLogger.Log($"[Power] device control software: {(summary.Length > 0 ? summary : "none found")}");
            _summary = summary;
            _last = new Snapshot(apps, gHelperMode);
            try { Refreshed?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[Power] after looking for device control software: {ex.Message}"); }
            return apps;
        }

        private static string? _summary;

        private static ControlAppState ClawState() => new(ControlSoftware.MsiCenterM, "MSI Center M", true,
            Devices.ClawExBridge.OemRunning, Scripted: true, Maker: true);

        private static ControlAppState ClawTweaksState()
        {
            Devices.ClawTweaksIntegration.Refresh();
            bool running = Devices.ClawTweaksIntegration.Running;
            return new(ControlSoftware.ClawTweaks, "Claw Tweaks", Devices.ClawTweaksIntegration.Installed || running,
                running, Scripted: false);
        }

        private static ControlAppState MakerUnknown() => Claw ? ClawState() : Legion
            ? new(ControlSoftware.LegionSpace, "Legion Space", false, false, Scripted: true, Maker: true)
            : new(ControlSoftware.ArmouryCrate, "Armoury Crate", false, false, Scripted: true, Maker: true);

        private static ControlAppState ArmouryCrateState()
        {
            bool installed = ArmouryCrateServices.Installed;
            // Only asked where it is installed: the question answers "not installed" by throwing, at every look.
            return new(ControlSoftware.ArmouryCrate, "Armoury Crate", installed, ArmouryCrateServices.Running, Scripted: true, Maker: true,
                Off: installed && ArmouryCrateServices.SwitchedOff());
        }

        private static ControlAppState LegionSpaceState()
        {
            bool running = LegionSpace.Running;
            bool installed = LegionSpace.Installed;
            return new(ControlSoftware.LegionSpace, "Legion Space", running || installed, running, Scripted: true, Maker: true,
                Off: installed && LegionSpace.ServiceOff());
        }

        // ── G-Helper ────────────────────────────────────────────────────

        private static ControlAppState GHelperState()
        {
            bool running = FindProcess(GHelperScripts.ProcessName, out string? path);
            // Remembered so it can be started again after Scarlett ended it (it has no installer or fixed folder).
            if (path != null && !string.Equals(path, SettingsStore.Data.GHelperPath, StringComparison.OrdinalIgnoreCase))
                SettingsStore.Data.GHelperPath = path;
            bool installed = running || GHelperStartupTask || File.Exists(SettingsStore.Data.GHelperPath ?? "");
            return new(ControlSoftware.GHelper, "G-Helper", installed, running, Scripted: true);
        }

        internal static string? UserSid
        {
            get
            {
                try { return WindowsIdentity.GetCurrent().User?.Value; }
                catch { return null; }
            }
        }

        /// <summary>True when G-Helper's "Run on startup" task is registered for this user (enabled or not).</summary>
        private static bool GHelperStartupTask
        {
            get
            {
                try
                {
                    foreach (var name in GHelperScripts.TaskNames(UserSid))
                    {
                        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\" + name);
                        if (key != null) return true;
                    }
                }
                catch { }
                return false;
            }
        }

        /// <summary>
        /// After a handoff to G-Helper: its startup task starts it, when there is one. Without one (it was started by
        /// hand), start the copy Scarlett last saw running, as the player would: unelevated, so G-Helper asks for its
        /// own admin rights if it wants them. Not on the UI thread.
        /// </summary>
        public static async Task StartGHelperAsync()
        {
            for (int i = 0; i < 6; i++)
            {
                if (FindProcess(GHelperScripts.ProcessName, out _)) return;
                await Task.Delay(500);
            }
            string? path = SettingsStore.Data.GHelperPath;
            if (!File.Exists(path ?? "")) { DebugLogger.Log("[Power] G-Helper didn't start and Scarlett doesn't know where it is"); return; }
            try
            {
                Process.Start(new ProcessStartInfo(path!) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! })?.Dispose();
                DebugLogger.Log($"[Power] started G-Helper from {path}");
            }
            catch (Exception ex) { DebugLogger.Log($"[Power] starting G-Helper failed: {ex.Message}"); }
        }

        /// <summary>G-Helper's controller mode is Auto (see <see cref="GHelperScripts.ControllerModeAuto"/>). Not on the UI thread.</summary>
        public static bool GHelperControllerModeAuto() => ReadGHelperControllerMode() == GHelperScripts.ModeAuto;

        /// <summary>G-Helper's controller mode from its settings, or null when they can't be read. Not on the UI thread.</summary>
        private static int? ReadGHelperControllerMode()
        {
            try
            {
                string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GHelper", "config.json");
                return File.Exists(config) ? GHelperScripts.ControllerMode(File.ReadAllText(config)) : null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] reading G-Helper's settings failed: {ex.Message}");
                return null;
            }
        }

        // ── Handheld Companion ──────────────────────────────────────────

        /// <summary>
        /// Handheld Companion hides the built-in controller behind a virtual one and only shows it again when it closes
        /// by itself, so Scarlett never ends it: it is recognized while it runs, and the player closes it.
        /// </summary>
        private static ControlAppState HandheldCompanionState()
        {
            bool running = FindProcess("HandheldCompanion", out _);
            return new(ControlSoftware.HandheldCompanion, "Handheld Companion", running, running, Scripted: false);
        }

        // ── Processes ───────────────────────────────────────────────────

        /// <summary>Whether a process with this name runs, and where its program is (readable for elevated ones too).</summary>
        private static bool FindProcess(string name, out string? path)
        {
            path = null;
            var found = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in found)
                {
                    var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)process.Id);
                    if (h == IntPtr.Zero) continue;
                    try
                    {
                        var sb = new StringBuilder(1024);
                        int len = sb.Capacity;
                        if (QueryFullProcessImageName(h, 0, sb, ref len)) { path = sb.ToString(); break; }
                    }
                    finally { CloseHandle(h); }
                }
                return found.Length > 0;
            }
            finally { foreach (var process in found) process.Dispose(); }
        }

        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    }
}
