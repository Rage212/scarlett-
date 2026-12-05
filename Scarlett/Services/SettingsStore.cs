using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.IO;
using System.Text.Json;
using Windows.Storage;

namespace Scarlett.Services
{
    /// <summary>Scarlett's own settings, kept in LocalState\scarlett-settings.json.</summary>
    public static class SettingsStore
    {
        private static readonly string PathOnDisk = Path.Combine(ApplicationData.Current.LocalFolder.Path, "scarlett-settings.json");
        private static ScarlettSettingsData? _data;
        private static readonly object WriteGate = new();

        public static event Action? Changed;

        public static ScarlettSettingsData Data
        {
            get
            {
                if (_data != null) return _data;
                bool hasSettings = File.Exists(PathOnDisk);
                try
                {
                    if (hasSettings)
                        _data = JsonSerializer.Deserialize(File.ReadAllText(PathOnDisk), ScarlettJsonContext.Default.ScarlettSettingsData);
                }
                catch (Exception ex) { DebugLogger.Log($"[Settings] read failed: {ex.Message}"); }
                _data ??= new ScarlettSettingsData();
                // Older settings without a clip preference still use the original default.
                if (!hasSettings) _data.QuickResumeClipsWhere = "off";
                MoveKeysToCredentialLocker(_data);
                if (DeviceProfile.UpgradeX20Selection(_data, AllyModel.Current)) Write(_data);
                return _data;
            }
        }

        public static void Save()
        {
            Write(Data);
            Changed?.Invoke();
        }

        // Quick Resume publishes its own change event. Session bookkeeping does not reload settings consumers.
        internal static void SaveQuickResume() => Write(Data);

        private static void Write(ScarlettSettingsData data)
        {
            lock (WriteGate)
            {
                string pending = PathOnDisk + ".pending";
                try
                {
                    File.WriteAllText(pending, JsonSerializer.Serialize(data, ScarlettJsonContext.Default.ScarlettSettingsData));
                    File.Move(pending, PathOnDisk, overwrite: true);
                }
                catch (Exception ex) { DebugLogger.Log($"[Settings] save failed: {ex.Message}"); }
            }
        }

        /// <summary>Older versions saved API keys in the settings file; move them to the Credential Locker once.</summary>
        private static void MoveKeysToCredentialLocker(ScarlettSettingsData d)
        {
            if (d.LegacySteamGridDbApiKey == null && d.LegacyIsThereAnyDealKey == null) return;
            // A key leaves the file only once the Credential Locker holds it, so a failure never loses it.
            if (Move(d.LegacySteamGridDbApiKey, "SteamGridDB")) d.LegacySteamGridDbApiKey = null;
            if (Move(d.LegacyIsThereAnyDealKey, "IsThereAnyDeal")) d.LegacyIsThereAnyDealKey = null;
            Write(d);
            DebugLogger.Log("[Settings] moved API keys to the Credential Locker");

            static bool Move(string? legacy, string name) =>
                Clean(legacy) is not { } key || SecretStore.Get(name) != null || SecretStore.Set(name, key);
        }

        public static string? Clean(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }
}
