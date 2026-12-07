using System;
using System.IO;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The base layer of the screen "off" while download mode is dark: brightness 0 under the black sleep screen. It is
    /// instant and works everywhere. Switching the monitor off itself (SC_MONITORPOWER) would put this Modern Standby
    /// device into standby within a fraction of a second and stop the downloads, so where a virtual display is set up,
    /// <see cref="PanelOff"/> goes further on top of this: it moves the desktop to that display alone, which powers the
    /// built-in panel off for real while the system stays awake. The brightness is kept on disk so
    /// <see cref="TurnOn"/> also works after a crash. Both methods block (WMI): call them off the UI thread.
    /// </summary>
    internal static class ScreenPower
    {
        private const string FileName = "sleep-brightness";

        public static void TurnOff()
        {
            if (File.Exists(StateFile)) return; // already off: keep the original brightness
            if (ScreenBrightness.Get() is not int brightness) { DebugLogger.Log("[Sleep] brightness unknown; screen left on"); return; }
            try { File.WriteAllText(StateFile, brightness.ToString()); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] brightness not saved, screen left on: {ex.Message}"); return; }
            ScreenBrightness.Set(0);
            DebugLogger.Log($"[Sleep] screen off (brightness {brightness}% → 0)");
        }

        /// <summary>Undo <see cref="TurnOff"/>, from this run or one that crashed. Does nothing if the screen wasn't turned off.</summary>
        public static void TurnOn()
        {
            try
            {
                if (!File.Exists(StateFile)) return;
                bool known = int.TryParse(File.ReadAllText(StateFile).Trim(), out int brightness);
                if (known) ScreenBrightness.Set(Math.Clamp(brightness, 0, 100));
                File.Delete(StateFile);
                DebugLogger.Log($"[Sleep] screen on (brightness {(known ? brightness + "%" : "unknown")})");
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] screen not turned back on: {ex.Message}"); }
        }

        private static string StateFile => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, FileName);
    }
}
