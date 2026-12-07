using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// The Windows Dynamic Lighting values Scarlett turned off, kept in the settings so they are put back even after a
    /// restart or a crash. <see cref="DynamicLightingSwitch.NotSet"/>: the value wasn't there (put back by removing it).
    /// </summary>
    public sealed class DynamicLightingRemembered
    {
        /// <summary>The controller's key under <c>Lighting\Devices</c> whose value <see cref="Device"/> was.</summary>
        public string? DeviceKey { get; set; }
        /// <summary>The controller's own <c>AmbientLightingEnabled</c> before Scarlett turned it off; null: not turned off.</summary>
        public int? Device { get; set; }
        /// <summary>The global <c>AmbientLightingEnabled</c> before Scarlett turned it off; null: not turned off.</summary>
        public int? Global { get; set; }

        public bool IsEmpty() => Device == null && Global == null;
    }

    /// <summary>
    /// Windows' Dynamic Lighting switch as Scarlett read it. <see cref="Present"/>: false when this Windows has no
    /// <c>Lighting</c> settings at all (nothing to switch). <see cref="DeviceKey"/>: the controller's key, or null when
    /// none was found. Values are <see cref="DynamicLightingSwitch.NotSet"/> when missing.
    /// </summary>
    internal sealed record DynamicLightingValues(bool Present, string? DeviceKey, int Device, int Global)
    {
        public static readonly DynamicLightingValues Absent = new(false, null, DynamicLightingSwitch.NotSet, DynamicLightingSwitch.NotSet);

        public string Describe() => !Present ? "no Dynamic Lighting settings"
            : $"controller {(DeviceKey == null ? "key not found" : DynamicLightingSwitch.Describe(Device))}, global {DynamicLightingSwitch.Describe(Global)}";
    }

    /// <summary>What the Dynamic Lighting row says about the switch.</summary>
    internal enum DynamicLightingShown
    {
        /// <summary>Not read yet, or no Dynamic Lighting settings were found.</summary>
        Unknown,
        On,
        /// <summary>Off for the controller only.</summary>
        OffForController,
        /// <summary>Off for every device (the global switch).</summary>
        Off,
    }

    /// <summary>The note under the Dynamic Lighting row in "On the controller" mode.</summary>
    internal enum DynamicLightingNote { None, NotSetYet, ScarlettTurnedOff, StillOn }

    /// <summary>
    /// The registry side of Windows Dynamic Lighting for the Ally's controller: <c>AmbientLightingEnabled</c> under
    /// <c>HKCU\Software\Microsoft\Lighting</c> (every device) and under <c>Lighting\Devices\&lt;device&gt;</c> (that
    /// device), the values Settings → Personalization → Dynamic Lighting writes. Rules:
    /// <list type="bullet">
    /// <item>Never creates a key: no <c>Lighting</c> settings means no Dynamic Lighting on this Windows, nothing to do.</item>
    /// <item>Touches only the controller's own key and the global value, never other devices or <c>Providers</c>. Both
    /// go off together: on the ROG Xbox Ally X the lights held during games with both off, and nothing Windows offers
    /// says reliably whether the controller's own value would be enough (LampArray.IsAvailable gave both answers).</item>
    /// <item>The original is remembered before Scarlett writes 0 (never Scarlett's own 0), and put back exactly, unless
    /// the user changed the value meanwhile: then it is left as they set it and forgotten.</item>
    /// </list>
    /// The decisions are pure (and tested); the registry access is thin, logs every read and write with [Lighting] and
    /// never throws. Package.appxmanifest exempts the <c>Lighting</c> key from the registry copy Windows keeps for a
    /// packaged app, so these writes reach the real settings.
    /// </summary>
    internal static class DynamicLightingSwitch
    {
        public const string LightingKey = @"Software\Microsoft\Lighting";
        public const string DevicesKey = LightingKey + @"\Devices";
        public const string ValueName = "AmbientLightingEnabled";
        public const int NotSet = -1;

        /// <summary>How long Windows is given to act on a changed value before Scarlett sends the lights again (milliseconds).</summary>
        public const int SettleMs = 2000;

        public static string Describe(int value) => value == NotSet ? "not set" : value.ToString();

        // ── Decisions (pure) ────────────────────────────────────────────

        /// <summary>
        /// The registry key name of a device: its interface path without the <c>\\?\</c> in front
        /// (<c>HID#VID_0B05&amp;PID_1B4C&amp;MI_00#…#{…}</c>). Null for no id.
        /// </summary>
        public static string? KeyNameFor(string? deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return null;
            string id = deviceId.Trim();
            if (id.StartsWith(@"\\?\", StringComparison.Ordinal) || id.StartsWith(@"\??\", StringComparison.Ordinal)) id = id[4..];
            return id.Length == 0 ? null : id;
        }

        /// <summary>
        /// The controller's key among the <c>Devices</c> subkeys: the one Scarlett remembered (to put back exactly
        /// what it changed), else the one named after the LampArray's device id, else the only one of ASUS's
        /// (<c>VID_0B05</c>). Null when none, or several of ASUS's and no id to tell them apart.
        /// </summary>
        public static string? DeviceKeyFor(string? deviceId, string? remembered, IEnumerable<string> subkeys)
        {
            var names = subkeys.ToList();
            string? Find(string? name) => name == null ? null : names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            if (Find(remembered) is { } kept) return kept;
            if (Find(KeyNameFor(deviceId)) is { } named) return named;
            var asus = names.Where(n => n.Contains("VID_0B05", StringComparison.OrdinalIgnoreCase)).ToList();
            return asus.Count == 1 ? asus[0] : null;
        }

        /// <summary>
        /// Turning a value off: what to write (null: nothing, it is off already), and the original to remember. An
        /// original already remembered stays; a value that is 0 now is never remembered (it may be Scarlett's own).
        /// </summary>
        public static int? TurnOff(int current, ref int? remembered)
        {
            if (current == 0) return null;
            remembered ??= current;
            return 0;
        }

        /// <summary>
        /// Putting a value back: what to write (null: nothing), and the remembered original is forgotten either way.
        /// Written only while the value is still Scarlett's 0; one the user changed meanwhile is left alone.
        /// <see cref="NotSet"/> as the result: remove the value.
        /// </summary>
        public static int? Restore(int current, ref int? remembered)
        {
            if (remembered is not { } before) return null;
            remembered = null;
            return current == 0 ? before : null;
        }

        /// <summary>What the row shows for these values.</summary>
        public static DynamicLightingShown Shown(DynamicLightingValues? values)
        {
            if (values is not { Present: true }) return DynamicLightingShown.Unknown;
            if (values.Global == 0) return DynamicLightingShown.Off;
            if (values.DeviceKey != null && values.Device == 0) return DynamicLightingShown.OffForController;
            return DynamicLightingShown.On;
        }

        /// <summary>
        /// The note under the row: before the lights were set, what Scarlett will do; switched off by Scarlett, that it
        /// turns it back on; still on, that Scarlett couldn't turn it off.
        /// </summary>
        public static DynamicLightingNote NoteFor(bool lightingSet, DynamicLightingShown shown, bool scarlettTurnedItOff)
        {
            if (!lightingSet) return DynamicLightingNote.NotSetYet;
            if (shown == DynamicLightingShown.On) return DynamicLightingNote.StillOn;
            if ((shown is DynamicLightingShown.Off or DynamicLightingShown.OffForController) && scarlettTurnedItOff) return DynamicLightingNote.ScarlettTurnedOff;
            return DynamicLightingNote.None;
        }

        // ── The registry ────────────────────────────────────────────────

        /// <summary>Reads the switch for the controller. Never creates anything; never throws.</summary>
        public static DynamicLightingValues Read(string? deviceId, string? rememberedKey)
        {
            try
            {
                using var lighting = Registry.CurrentUser.OpenSubKey(LightingKey);
                if (lighting == null) return DynamicLightingValues.Absent;
                int global = ValueOf(lighting);
                string? keyName = null;
                int device = NotSet;
                using (var devices = lighting.OpenSubKey("Devices"))
                {
                    if (devices != null)
                    {
                        keyName = DeviceKeyFor(deviceId, rememberedKey, devices.GetSubKeyNames());
                        if (keyName != null)
                        {
                            using var key = devices.OpenSubKey(keyName);
                            if (key == null) keyName = null;
                            else device = ValueOf(key);
                        }
                    }
                }
                return new DynamicLightingValues(true, keyName, device, global);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lighting] reading Windows Dynamic Lighting failed: {ex.Message}");
                return DynamicLightingValues.Absent;
            }
        }

        /// <summary>
        /// Turns Dynamic Lighting off for the controller. The original is remembered and saved (<paramref name="save"/>)
        /// before the write, so a crash in between still puts it back. True when a value was written.
        /// </summary>
        public static bool TurnOffDevice(string? deviceId, DynamicLightingRemembered remembered, Action save, string why)
        {
            var now = Read(deviceId, remembered.DeviceKey);
            DebugLogger.Log($"[Lighting] Windows Dynamic Lighting ({why}): {now.Describe()}");
            if (!now.Present) return false;
            if (now.DeviceKey == null)
            {
                DebugLogger.Log("[Lighting] no Dynamic Lighting key for the controller: its own switch can't be turned off");
                return false;
            }
            // Read() prefers the remembered key; another key here means that one is gone, and its original with it.
            int? keep = remembered.DeviceKey == null || string.Equals(remembered.DeviceKey, now.DeviceKey, StringComparison.OrdinalIgnoreCase)
                ? remembered.Device : null;
            if (TurnOff(now.Device, ref keep) is not { } next) return false;
            remembered.DeviceKey = now.DeviceKey;
            remembered.Device = keep;
            save();
            return Write($@"{DevicesKey}\{now.DeviceKey}", now.Device, next, "for the controller");
        }

        /// <summary>Turns Dynamic Lighting off for every device, remembering the original first. True when written.</summary>
        public static bool TurnOffGlobal(DynamicLightingRemembered remembered, Action save)
        {
            var now = Read(null, remembered.DeviceKey);
            if (!now.Present) return false;
            int? keep = remembered.Global;
            if (TurnOff(now.Global, ref keep) is not { } next) return false;
            remembered.Global = keep;
            save();
            return Write(LightingKey, now.Global, next, "for every device");
        }

        /// <summary>
        /// Puts back what Scarlett turned off (see <see cref="Restore(int, ref int?)"/>) and forgets it, then saves.
        /// </summary>
        public static void RestoreAll(string? deviceId, DynamicLightingRemembered remembered, Action save, string why)
        {
            var now = Read(deviceId, remembered.DeviceKey);
            DebugLogger.Log($"[Lighting] putting Windows Dynamic Lighting back ({why}): {now.Describe()}");
            if (remembered.Device != null)
            {
                int? keep = remembered.Device;
                bool sameKey = now.DeviceKey != null && string.Equals(now.DeviceKey, remembered.DeviceKey, StringComparison.OrdinalIgnoreCase);
                if (!sameKey)
                    DebugLogger.Log("[Lighting] the controller's Dynamic Lighting key is gone: nothing to put back for it");
                else if (Restore(now.Device, ref keep) is { } next)
                    Write($@"{DevicesKey}\{now.DeviceKey}", now.Device, next, "for the controller");
                else
                    DebugLogger.Log($"[Lighting] Dynamic Lighting for the controller is {Describe(now.Device)} now, not Scarlett's 0: left as the user set it");
                remembered.Device = null;
                remembered.DeviceKey = null;
            }
            if (remembered.Global != null)
            {
                int? keep = remembered.Global;
                if (!now.Present)
                    DebugLogger.Log("[Lighting] Windows' Dynamic Lighting settings are gone: nothing to put back");
                else if (Restore(now.Global, ref keep) is { } next)
                    Write(LightingKey, now.Global, next, "for every device");
                else
                    DebugLogger.Log($"[Lighting] Dynamic Lighting for every device is {Describe(now.Global)} now, not Scarlett's 0: left as the user set it");
                remembered.Global = null;
            }
            save();
        }

        private static int ValueOf(RegistryKey key) => key.GetValue(ValueName) is int value ? value : NotSet;

        private static bool Write(string subKey, int before, int value, string what)
        {
            try
            {
                // Opened, never created: a key that went away is left gone.
                using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
                if (key == null)
                {
                    DebugLogger.Log($"[Lighting] Windows Dynamic Lighting {what}: the key is gone, nothing written");
                    return false;
                }
                if (value == NotSet) key.DeleteValue(ValueName, throwOnMissingValue: false);
                else key.SetValue(ValueName, value, RegistryValueKind.DWord);
                DebugLogger.Log($"[Lighting] Windows Dynamic Lighting {what}: {ValueName} {Describe(before)} -> {Describe(value)}");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Lighting] writing Windows Dynamic Lighting {what} failed: {ex.Message}");
                return false;
            }
        }
    }
}
