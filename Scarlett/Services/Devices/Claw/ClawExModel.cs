using Microsoft.Win32;
using System;

namespace Scarlett.Services.Devices
{
    // Hardware matching only, not the UI's selected device profile. Fail closed on another Claw generation.
    internal static class ClawExModel
    {
        internal const string Id = "CG3EM";
        internal const string Name = "MSI Claw 8 EX AI+";
        internal static bool Matches(string? manufacturer, string? product, string? board)
        {
            if (manufacturer == null || !(manufacturer.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase)
                || manufacturer.Equals("MSI", StringComparison.OrdinalIgnoreCase))) return false;
            return string.Equals(board?.Trim(), "MS-1T91", StringComparison.OrdinalIgnoreCase)
                || (product?.Contains("CG3EM", StringComparison.OrdinalIgnoreCase) == true
                    && product.Contains("Claw", StringComparison.OrdinalIgnoreCase));
        }
        internal static bool Current => Detected.Value;
        private static readonly Lazy<bool> Detected = new(() =>
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                return Matches(bios?.GetValue("SystemManufacturer") as string,
                    bios?.GetValue("SystemProductName") as string, bios?.GetValue("BaseBoardProduct") as string);
            }
            catch { return false; }
        });
        // Limits observed on the EX in MSI Center M; no other MSI model uses these.
        internal static (int Pl1, int Pl2) Limits(int steady, int boost) =>
            (Math.Clamp(steady, 8, 35), Math.Clamp(boost, Math.Clamp(steady, 8, 35) + 2, 45));
    }
}
