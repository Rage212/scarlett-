using System;
using System.IO;
using Scarlett.Services;
using Windows.Storage;

namespace Scarlett.Theming
{
    internal static class StudioStore
    {
        private static string FilePath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "appearance-studio.json");
        internal static StudioDocument Current { get; private set; } = new(1, null, Array.Empty<StudioProfile>());

        internal static void Load()
        {
            try
            {
                string path = FilePath;
                var current = Read(path);
                var recovered = current ?? Read(path + ".backup");
                if (recovered != null) Current = recovered;
                else if (!File.Exists(path) && !File.Exists(path + ".backup") &&
                    !File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "scarlett-settings.json")))
                    Save(Current with { Active = StudioProfile.Signature });

                if (current == null && (recovered != null || File.Exists(path)))
                    DebugLogger.Log("[Appearance Studio] Invalid profile store; loaded a safe appearance.");
            }
            catch (Exception ex) { DebugLogger.Log($"[Appearance Studio] Could not load profiles: {ex.Message}"); }
        }

        private static StudioDocument? Read(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return file.Exists && file.Length <= StudioProfile.FileLimit ? StudioJson.ReadDocument(File.ReadAllText(path)) : null;
            }
            catch (IOException) { return null; }
        }

        internal static bool Save(StudioDocument next)
        {
            string json = StudioJson.Write(next);
            if (StudioJson.ReadDocument(json) == null) return false;
            try
            {
                string path = FilePath;
                string pending = path + ".pending";
                File.WriteAllText(pending, json);
                if (Read(path) != null) File.Replace(pending, path, path + ".backup");
                else File.Move(pending, path, overwrite: true);
                Current = next;
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Appearance Studio] Could not save profiles: {ex.Message}");
                return false;
            }
        }
    }
}
