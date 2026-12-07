using System;

namespace Scarlett.Services
{
    /// <summary>The built-in display's brightness (WMI), shared by the Command Center widget and the sleep flow.</summary>
    internal static class ScreenBrightness
    {
        /// <summary>Brightness in percent, or null when the display doesn't report it.</summary>
        public static int? Get()
        {
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
                foreach (System.Management.ManagementObject o in s.Get()) return Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch { }
            return null;
        }

        public static void Set(int percent)
        {
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
                foreach (System.Management.ManagementObject o in s.Get()) o.InvokeMethod("WmiSetBrightness", new object[] { 1u, (byte)percent });
            }
            catch (Exception ex) { DebugLogger.Log($"[Brightness] setting {percent}% failed: {ex.Message}"); }
        }
    }
}
