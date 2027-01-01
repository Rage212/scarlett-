using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace Scarlett.Services.Devices
{
    // Conflict detection only. Scarlett never installs, launches or calls Claw Tweaks.
    internal static class ClawTweaksIntegration
    {
        private const string PackageName = "MSIClaw.ClawTweaks";
        private const string Publisher = "CN=632C25E4-B6CB-4B80-A9DB-AAB4012EE37A";
        private static volatile bool _installed, _running;
        private static int _looked;
        internal static bool Installed => _installed;
        internal static bool Running => _running;
        internal static bool BlocksNative
        {
            get
            {
                if (!ClawExModel.Current) return false;
                if (Volatile.Read(ref _looked) == 0) Refresh();
                return Installed || Running;
            }
        }

        private static Package? FindPackage() => new PackageManager()
            .FindPackagesForUser(string.Empty).FirstOrDefault(p =>
                string.Equals(p.Id.Name, PackageName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Id.Publisher, Publisher, StringComparison.OrdinalIgnoreCase));

        // Public upstream installer runs its hardware backend as XboxGamingBarHelper, not ClawTweaks.exe.
        // Check even when the package has been removed or the front-end window is closed.
        internal static void Refresh()
        {
            if (!ClawExModel.Current) return;
            try { _installed = FindPackage() != null; }
            catch (Exception ex) { _installed = true; DebugLogger.Log("[Claw Tweaks] package query failed: " + ex.Message); }
            try
            {
                var helpers = Process.GetProcessesByName("XboxGamingBarHelper");
                try { _running = helpers.Length > 0; }
                finally { foreach (var p in helpers) p.Dispose(); }
            }
            catch { _running = true; } // failure to check is not permission to write hardware
            Volatile.Write(ref _looked, 1);
        }

        internal static bool NativeBlockedNow()
        {
            Refresh();
            return BlocksNative;
        }

    }
}
