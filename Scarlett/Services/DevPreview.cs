using Scarlett.Services.Power;
using System;
using System.IO;

namespace Scarlett.Services
{
    /// <summary>
    /// Development only: look at Scarlett as it appears on a handheld, on a PC that isn't one. A file named
    /// dev-device in the app's LocalState folder makes Scarlett detect that model. It holds an ROG Ally's board code
    /// ("RC71L", "RC72L", "RC73X"…) or Lenovo's product id for a Legion Go ("83E1", "83N0", "83L3"…). Nothing is sent
    /// to the hardware and the maker's software is left alone: power control only logs what it would do. F1 and F2
    /// stand in for the Library and Command Center buttons (Legion L and Legion R).
    /// </summary>
    internal static class DevPreview
    {
        /// <summary>A dev preview (a previewed device or the demo home) is running on a desktop PC: skip the Xbox mode checks.</summary>
        internal static bool Active => LegionModel.PreviewProduct != null || AllyModel.PreviewBoard != null || FrozenHome;

        /// <summary>
        /// Development only, for demo recordings: a file named dev-demo-home in LocalState keeps Home exactly as the
        /// copied library.json and Quick Resume entries describe it. The stores aren't re-scanned and suspended games
        /// whose processes don't exist on this PC stay in Quick Resume. Also lets dev-sleep-screen be dropped in at any
        /// time (see SleepCoordinator.DevPreview). Stays on until the file is deleted. The file may hold a size such as
        /// "2560x1440": Scarlett and its sleep screens then fill that area at the top left instead of the whole display,
        /// to record another device's layout on a PC whose display has a different shape.
        /// </summary>
        internal static bool FrozenHome { get; private set; }

        /// <summary>The demo area from dev-demo-home, or null for the whole display.</summary>
        internal static Windows.Graphics.RectInt32? DemoBounds { get; private set; }

        /// <summary>
        /// Development only: a file named dev-update-screen in LocalState shows the "Scarlett updated" screen (UpdatePage)
        /// at every start, with the Unreleased notes and every setup step whatever the device. Finishing it doesn't mark
        /// the update as seen, but the answers given are applied like any setting (on an Ally, "Turn on" turns Enhanced
        /// sleep on). The file may hold the version to show it as updated from ("0.1.8"); empty means 0.1.9. Null when the
        /// file isn't there.
        /// </summary>
        internal static string? UpdateScreenFrom { get; private set; }

        /// <summary>Called first thing at startup, before anything asks which device this is.</summary>
        internal static void Load()
        {
            try
            {
                string demo = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-demo-home");
                FrozenHome = File.Exists(demo);
                if (FrozenHome)
                {
                    var size = File.ReadAllText(demo).Trim().Split('x');
                    if (size.Length == 2 && int.TryParse(size[0], out int w) && int.TryParse(size[1], out int h) && w > 0 && h > 0)
                        DemoBounds = new Windows.Graphics.RectInt32(0, 0, w, h);
                    DebugLogger.Log($"[Dev] demo home: library and Quick Resume are frozen as stored, area {(DemoBounds is { } b ? $"{b.Width}x{b.Height}" : "full display")}");
                }
            }
            catch { }
            try
            {
                string update = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-update-screen");
                if (File.Exists(update))
                {
                    UpdateScreenFrom = File.ReadAllText(update).Trim();
                    DebugLogger.Log($"[Dev] update screen at every start, as updated from {(UpdateScreenFrom.Length > 0 ? UpdateScreenFrom : "0.1.9")}; not marked as seen when finished, but its answers are applied");
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Dev] update screen preview not loaded: {ex.Message}"); }
            try
            {
                string file = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-device");
                if (!File.Exists(file)) return;
                string device = File.ReadAllText(file).Trim();
                if (device.Length == 0) return;
                if (device.StartsWith("RC7", StringComparison.OrdinalIgnoreCase)) AllyModel.PreviewBoard = device.ToUpperInvariant();
                else LegionModel.PreviewProduct = device;
                DebugLogger.Log($"[Dev] previewing device '{device}': hardware calls are logged, not made");
            }
            catch (Exception ex) { DebugLogger.Log($"[Dev] device preview not loaded: {ex.Message}"); }
        }
    }
}
