using Microsoft.UI.Dispatching;
using System;
using System.IO;
using System.Threading;
using Windows.Gaming.Input;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The built-in controls while download mode is dark: the Ally's controller switched off through its controller chip
    /// (the switch AllyController.Reconnect uses), and back on afterwards with the mapping written again. A flag file
    /// next to the brightness one makes <see cref="TurnOn"/> work after a crash too. <see cref="TurnOn"/> also brings
    /// back a controller that anything else left off (Quick Resume's reconnect failing halfway did, on the ROG Xbox
    /// Ally X): it runs at every start. Both methods block: call them off the UI thread. The stick lights are
    /// SleepCoordinator's to switch, around these (AllyLighting.SetDark).
    /// </summary>
    internal static class ControlsPower
    {
        private const string FileName = "sleep-controller-off";

        public static void TurnOff()
        {
            try { File.WriteAllText(StateFile, DateTime.UtcNow.ToString("O")); } // first: a crash mid-switch still turns it back on
            catch (Exception ex) { DebugLogger.Log($"[Sleep] controller left on (flag not written): {ex.Message}"); return; }
            if (AllyController.SetEnabled(false)) DebugLogger.Log("[Sleep] controller off");
            else
            {
                DebugLogger.Log("[Sleep] controller not switched off (not found, or the chip refused)");
                try { File.Delete(StateFile); } catch { }
                // A refused switch is answered by switching on again, and the chip forgets its mapping when it is.
                GameControllerMapping.Rewrite();
            }
        }

        /// <summary>
        /// Undo <see cref="TurnOff"/>, from this run or one that crashed, and bring back a controller that was left
        /// off some other way. Does nothing if the controller wasn't switched off.
        /// </summary>
        public static void TurnOn(DispatcherQueue? ui)
        {
            if (!File.Exists(StateFile))
            {
                if (!AllyController.LeftOff()) return;
                DebugLogger.Log("[Sleep] the built-in controller is switched off and nothing of Scarlett's says why; switching it on");
            }
            using var arrived = new ManualResetEventSlim();
            void Added(object? sender, Gamepad gamepad) => arrived.Set();
            Gamepad.GamepadAdded += Added;
            try
            {
                if (!AllyController.SetEnabled(true))
                {
                    DebugLogger.Log("[Sleep] the controller didn't come back on; trying again next start");
                    return;
                }
                try { File.Delete(StateFile); } catch { }
                // The chip acknowledges before Windows has added the gamepad (as after Reconnect); then write the mapping again.
                arrived.Wait(TimeSpan.FromSeconds(1));
                DebugLogger.Log("[Sleep] controller on");
            }
            finally { Gamepad.GamepadAdded -= Added; }
            if (ui == null || !ui.TryEnqueue(GameControllerMapping.Rewrite)) GameControllerMapping.Rewrite();
        }

        private static string StateFile => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, FileName);
    }
}
