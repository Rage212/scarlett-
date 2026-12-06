using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Scarlett.Services.Power;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using Windows.UI;

namespace Scarlett.Services
{
    // Use only Windows' standard LampArray API, never raw vendor HID reports.
    internal static class AllyLighting
    {
        private static LampArray? _active;
        internal static async Task<string> ApplyAsync(uint rgb, int brightness)
        {
            if (AllyModel.Current == null) return "A recognized ROG Ally is required.";
            try
            {
                var candidates = new List<LampArray>();
                foreach (var device in await DeviceInformation.FindAllAsync(LampArray.GetDeviceSelector()))
                {
                    var lamp = await LampArray.FromIdAsync(device.Id);
                    if (lamp != null && lamp.IsConnected && lamp.HardwareVendorId == 0x0B05 &&
                        lamp.LampArrayKind == LampArrayKind.GameController)
                        candidates.Add(lamp);
                }
                if (candidates.Count != 1)
                    return candidates.Count == 0 ? "No ASUS controller lighting interface exposed by Windows." : "Multiple ASUS lighting controllers found; disconnect extras before applying.";
                var target = candidates[0];
                if (!target.IsAvailable) return "Lighting control unavailable; check Windows Dynamic Lighting and Armoury Crate.";
                target.BrightnessLevel = Math.Clamp(brightness, 0, 100) / 100.0;
                target.SetColor(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
                _active = target;
                return "Lighting request sent. Verify the rings on your Ally.";
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lighting] {ex.Message}");
                return "Windows could not apply lighting.";
            }
        }
    }
}
