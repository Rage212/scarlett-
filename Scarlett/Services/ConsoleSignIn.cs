using Microsoft.Win32;
using Scarlett.Services.Power;
using System;
using System.Runtime.InteropServices;
using Windows.Storage;

namespace Scarlett.Services
{
    internal static class ConsoleSignIn
    {
        internal const string SettingsUri = "ms-settings:signinoptions";
        internal const string AutologonUri = "https://learn.microsoft.com/sysinternals/downloads/autologon";
        private const string BackupKey = "ConsoleWakeSignInBackup";
        private static readonly Guid NoSubgroup = new("fea3413e-7e05-4911-9a71-700331f1c294");
        private static readonly Guid ConsoleLock = new("0e796bdb-100d-47d6-a2d5-f7d2daa51f51");

        private static Windows.Foundation.Collections.IPropertySet Settings => ApplicationData.Current.LocalSettings.Values;
        internal static bool HasWakeBackup => Settings.ContainsKey(BackupKey);

        // Read only the documented enable flag. The Microsoft Autologon GUI owns all credential handling.
        internal static bool? StartupSignIn
        {
            get
            {
                try
                {
                    using var winlogon = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon");
                    return winlogon == null ? null : string.Equals(winlogon.GetValue("AutoAdminLogon") as string, "1", StringComparison.Ordinal);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[ConsoleMode] cannot read automatic sign-in status: {ex.GetType().Name}");
                    return null;
                }
            }
        }

        internal static bool EnableWake()
        {
            if (HasWakeBackup) return false;
            if (AllyPower.ActivePlan() is not Guid plan || Read(plan, true) is not uint ac || Read(plan, false) is not uint dc)
                return false;
            var backup = new WakeSignInPolicy(plan, ac, dc);
            if (!backup.IsValid) return false;

            // Persist recovery information before changing either source.
            Settings[BackupKey] = FormattableString.Invariant($"{plan:D}|{ac}|{dc}");
            if (!backup.Apply((source, value) => Write(plan, source, value)) ||
                !ReactivateIfCurrent(plan) || Read(plan, true) != 0 || Read(plan, false) != 0)
            {
                RestoreWake();
                return false;
            }

            DebugLogger.Log($"[ConsoleMode] disabled wake sign-in for power plan {plan} (AC/DC)");
            return true;
        }

        internal static bool RestoreWake()
        {
            if (!Settings.TryGetValue(BackupKey, out var saved)) return true;
            if (saved is not string text) return false;
            string[] parts = text.Split('|');
            if (parts.Length != 3 || !Guid.TryParse(parts[0], out var plan) ||
                !uint.TryParse(parts[1], out uint ac) || !uint.TryParse(parts[2], out uint dc))
                return false;

            var backup = new WakeSignInPolicy(plan, ac, dc);
            if (!backup.IsValid ||
                !backup.Restore(source => Read(plan, source), (source, value) => Write(plan, source, value)) ||
                !ReactivateIfCurrent(plan)) return false;

            Settings.Remove(BackupKey);
            DebugLogger.Log($"[ConsoleMode] restored wake sign-in values for power plan {plan}");
            return true;
        }

        private static bool ReactivateIfCurrent(Guid plan) =>
            AllyPower.ActivePlan() is Guid active && (active != plan || AllyPower.SetActivePlan(plan));

        private static uint? Read(Guid plan, bool pluggedIn)
        {
            uint index;
            uint result = pluggedIn
                ? PowerReadACValueIndex(IntPtr.Zero, in plan, in NoSubgroup, in ConsoleLock, out index)
                : PowerReadDCValueIndex(IntPtr.Zero, in plan, in NoSubgroup, in ConsoleLock, out index);
            if (result == 0) return index;
            DebugLogger.Log($"[ConsoleMode] reading wake sign-in failed (AC={pluggedIn}, Win32 {result})");
            return null;
        }

        private static bool Write(Guid plan, bool pluggedIn, uint index)
        {
            uint result = pluggedIn
                ? PowerWriteACValueIndex(IntPtr.Zero, in plan, in NoSubgroup, in ConsoleLock, index)
                : PowerWriteDCValueIndex(IntPtr.Zero, in plan, in NoSubgroup, in ConsoleLock, index);
            if (result != 0)
                DebugLogger.Log($"[ConsoleMode] writing wake sign-in failed (AC={pluggedIn}, Win32 {result})");
            return result == 0;
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(IntPtr root, in Guid plan, in Guid subgroup, in Guid setting, out uint index);
        [DllImport("powrprof.dll")]
        private static extern uint PowerReadDCValueIndex(IntPtr root, in Guid plan, in Guid subgroup, in Guid setting, out uint index);
        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteACValueIndex(IntPtr root, in Guid plan, in Guid subgroup, in Guid setting, uint index);
        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteDCValueIndex(IntPtr root, in Guid plan, in Guid subgroup, in Guid setting, uint index);
    }
}
