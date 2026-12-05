using System;
using System.IO;
using Windows.Storage;

namespace Scarlett.Services
{
    /// <summary>Copies user data once from the former package family without removing that installation.</summary>
    internal static class ForkMigration
    {
        private const string Legacy = "Scarlett_yzt3y8c8yzts0";

        internal static void Run()
        {
            try
            {
                var data = ApplicationData.Current;
                if (data.LocalSettings.Values.ContainsKey("ForkMigrationComplete")) return;
                string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Packages", Legacy, "LocalState");
                if (Directory.Exists(source))
                {
                    foreach (string name in new[] { "scarlett-settings.json", "manual.json", "played.json",
                        "playtime.json", "playtime-launchers.json", "art-overrides.json" })
                    {
                        string from = Path.Combine(source, name);
                        string to = Path.Combine(data.LocalFolder.Path, name);
                        if (!File.Exists(from) || File.Exists(to)) continue;
                        string temp = to + ".migration";
                        File.Copy(from, temp, overwrite: true);
                        File.Move(temp, to);
                    }

                    try
                    {
                        const string key = "ConsoleWakeSignInBackup";
                        var old = Windows.Management.Core.ApplicationDataManager.CreateForPackageFamily(Legacy);
                        if (!data.LocalSettings.Values.ContainsKey(key) && old.LocalSettings.Values.TryGetValue(key, out var value) &&
                            value is string original)
                            data.LocalSettings.Values[key] = original;
                    }
                    catch (Exception ex) { DebugLogger.Log($"[Migration] prior package's wake setting backup is unavailable: {ex.Message}"); }
                }
                data.LocalSettings.Values["ForkMigrationComplete"] = true;
            }
            catch (Exception ex) { DebugLogger.Log($"[Migration] could not copy legacy settings: {ex.Message}"); }
        }
    }
}
