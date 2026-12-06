using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;

namespace Scarlett.Pages
{
    public sealed partial class ShellPage
    {
        private bool _applyingAllyLighting;
        private bool _backingUpSaves;
        private PadRow[] AllyLightingRows()
        {
            var d = SettingsStore.Data;
            return new PadRow[]
            {
                new() { Label = "Ring colour", Value = () => d.AllyRingColour, Invoke = () =>
                    EditText("Ring colour", "#RRGGBB", d.AllyRingColour, v => { d.AllyRingColour = v ?? "#00FF80"; SettingsStore.Save(); ActiveSettings?.Refresh(); },
                    v => ThemePalette.TryColor(v, out _)) },
                new() { Label = "Brightness", Value = () => $"{Math.Clamp(d.AllyRingBrightness, 0, 100)}%",
                    Adjust = dir => { d.AllyRingBrightness = Math.Clamp(d.AllyRingBrightness + 5 * Math.Sign(dir), 0, 100); SettingsStore.Save(); } },
                new() { Label = "Match theme accent", Invoke = () => { d.AllyRingColour = ThemePalette.Hex((Appearance.Palette ?? ThemePalette.Original).Get(ThemeRole.Focus)); SettingsStore.Save(); ActiveSettings?.Refresh(); } },
                new() { Label = "Apply ring lighting (experimental)", Detail = "Applies while Scarlett can control the Windows lighting device. Other apps may override it.", Invoke = ApplyAllyRingLighting },
                new() { Label = "Windows Dynamic Lighting settings", Invoke = () => _ = OpenUriAsync("ms-settings:personalization-lighting") },
            };
        }

        private async void ApplyAllyRingLighting()
        {
            if (_applyingAllyLighting) return;
            _applyingAllyLighting = true;
            try
            {
                var d = SettingsStore.Data;
                if (!ThemePalette.TryColor(d.AllyRingColour, out uint rgb)) { ShowToast("Enter a valid #RRGGBB colour."); return; }
                ShowToast(await AllyLighting.ApplyAsync(rgb, d.AllyRingBrightness));
            }
            finally { _applyingAllyLighting = false; }
        }

        private PadRow[] RemotePlayRows() => new PadRow[]
        {
            new() { Label = "Moonlight", Detail = "Find installed Moonlight streaming clients.", Invoke = () => FindRemoteClients("Moonlight", new[] { "Moonlight" }) },
            new() { Label = "Xbox Remote Play", Detail = "Open the installed Xbox app or a compatible client.", Invoke = () => FindRemoteClients("Xbox", new[] { "Xbox", "Greenlight", "XBPlay" }) },
            new() { Label = "PlayStation Remote Play", Detail = "Find an installed PS Remote Play or Chiaki client.", Invoke = () => FindRemoteClients("PlayStation", new[] { "PS Remote Play", "Chiaki", "PlayStation Remote Play" }) },
        };

        private async void FindRemoteClients(string title, string[] names)
        {
            try
            {
                var programs = await Task.Run(ManualLibrary.FindInstalledPrograms);
                var matches = programs.Where(p => names.Any(n => string.Equals(n, p.Name, StringComparison.OrdinalIgnoreCase) ||
                    p.Name.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase)))
                    .Where(p => p.Kind == LaunchKind.Aumid || (p.Kind == LaunchKind.Exe && p.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                var panel = new PadPanel(PanelSide.Full, "", title, settingsRows: true);
                panel.List.SetRows(matches.Length == 0 ? new[] { new PadRow { Label = "No matching installed client", Detail = "Install a supported streaming client first.", Enabled = false } }
                    : matches.Select(p => new PadRow { Label = p.Name, Detail = "Open installed client", Invoke = () =>
                        Confirm(PanelSide.Full, "Open " + p.Name + "?", "Open", () => LaunchRemoteClient(p)) }).ToArray());
                PushSettingsPage(panel, title);
            }
            catch (Exception ex) { DebugLogger.Log($"[RemotePlay] {ex.Message}"); ShowToast("Could not discover streaming clients."); }
        }

        private void LaunchRemoteClient(InstalledProgram p)
        {
            try
            {
                if (p.Kind == LaunchKind.Aumid)
                    Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + p.Target) { UseShellExecute = true })?.Dispose();
                else if (p.Kind == LaunchKind.Exe && File.Exists(p.Target) && p.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    Process.Start(new ProcessStartInfo(p.Target) { UseShellExecute = true })?.Dispose();
                else ShowToast("Client no longer available.");
            }
            catch (Exception ex) { DebugLogger.Log($"[RemotePlay] {ex.Message}"); ShowToast("Could not open client."); }
        }

        private PadRow[] StorageAndBackupRows() => new PadRow[]
        {
            new() { Label = "Drive usage", OpensPage = true, Invoke = OpenDriveUsage },
            new() { Label = "Back up a save folder", Detail = "Choose a folder and a new ZIP archive. Close the game first.", Invoke = BackUpSaveFolder },
        };

        private void OpenDriveUsage()
        {
            try
            {
                var games = LibraryService.Games;
                var rows = new List<PadRow>();
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) continue;
                    try
                    {
                        if (!drive.IsReady || drive.TotalSize <= 0) continue;
                        var root = drive.RootDirectory.FullName;
                        int count = games.Count(g => !string.IsNullOrEmpty(g.InstallDir) && g.InstallDir.StartsWith(root, StringComparison.OrdinalIgnoreCase));
                        double free = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                        double total = drive.TotalSize / (1024.0 * 1024 * 1024);
                        rows.Add(new PadRow { Label = drive.Name, Detail = $"{count} known game installations · {total:F1} GiB capacity",
                            Value = () => $"{free:F1} GiB free" });
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                if (rows.Count == 0) rows.Add(new PadRow { Label = "No accessible local drives", Enabled = false });
                var panel = new PadPanel(PanelSide.Full, "", "Drive usage", settingsRows: true);
                panel.List.SetRows(rows);
                PushSettingsPage(panel, "Drive usage");
            }
            catch (Exception ex) { DebugLogger.Log($"[Storage] {ex.Message}"); ShowToast("Could not read drive usage."); }
        }

        private async void BackUpSaveFolder()
        {
            if (_backingUpSaves) return;
            _backingUpSaves = true;
            try
            {
                var folders = new FolderPicker();
                folders.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(folders, App.MainHwnd);
                var folder = await folders.PickSingleFolderAsync();
                if (folder == null || string.IsNullOrWhiteSpace(folder.Path)) return;
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Path));
                if (string.Equals(root, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase) ||
                    (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                { ShowToast("Choose a specific save folder, not a drive or linked folder."); return; }
                var picker = new FileSavePicker { SuggestedFileName = "scarlett-save-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
                picker.FileTypeChoices.Add("ZIP backup", new[] { ".zip" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                var output = await picker.PickSaveFileAsync();
                if (output == null || string.IsNullOrWhiteSpace(output.Path)) return;
                var destination = Path.GetFullPath(output.Path);
                if (destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                { ShowToast("Choose a backup destination outside the save folder."); return; }
                // Create in a new temporary file, so an incomplete archive never replaces a valid backup.
                await Task.Run(() => WriteSaveArchive(root, destination));
                ShowToast("Local save backup created.");
            }
            catch (Exception ex) { DebugLogger.Log($"[SaveBackup] {ex.Message}"); ShowToast("Backup failed. Existing save files were not changed."); }
            finally { _backingUpSaves = false; }
        }

        private static void WriteSaveArchive(string root, string destination)
        {
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
                long bytes = 0;
                int count = 0;
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    foreach (var path in Directory.EnumerateFiles(root, "*", options))
                    {
                        var size = new FileInfo(path).Length;
                        if (++count > 10000 || size > 2L * 1024 * 1024 * 1024 - bytes)
                            throw new IOException("Backup exceeds the 2 GiB or 10,000 file safety limit.");
                        bytes += size;
                        zip.CreateEntryFromFile(path, Path.GetRelativePath(root, path).Replace('\\', '/'), CompressionLevel.Fastest);
                    }
                }
                File.Move(temporary, destination, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private PadRow[] StartupExperienceRows() => new PadRow[]
        {
            new() { Label = "Launcher startup sound", Detail = "Play the standard UI sound when Scarlett launches; respects the main sound setting.",
                Value = () => SettingsStore.Data.LauncherStartupSound ? "On" : "Off", Adjust = _ =>
                { SettingsStore.Data.LauncherStartupSound = !SettingsStore.Data.LauncherStartupSound; SettingsStore.Save(); } },
            new() { Label = "Preview startup sound", Invoke = () => UiSound.Play(ElementSoundKind.Show) },
        };
    }
}
