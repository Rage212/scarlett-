using Microsoft.Win32;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Emulated games you added, and the search for emulators and their games on this device
    /// (EmuDeck, RetroArch, Dolphin and the other emulators in <see cref="Emulators"/>).
    /// </summary>
    public static class EmulatedLibrary
    {
        private static readonly string PathOnDisk = Path.Combine(ApplicationData.Current.LocalFolder.Path, "emulated.json");
        private static List<Game>? _entries;
        private static readonly object ScanGate = new();
        private static Task<EmulationScanResult>? _scan;

        public static List<Game> Entries
        {
            get
            {
                if (_entries != null) return _entries;
                try
                {
                    if (File.Exists(PathOnDisk))
                        _entries = JsonSerializer.Deserialize(File.ReadAllText(PathOnDisk), ScarlettJsonContext.Default.ListGame);
                }
                catch (Exception ex) { DebugLogger.Log($"[Emulation] read failed: {ex.Message}"); }
                return _entries ??= new List<Game>();
            }
        }

        /// <summary>True when this ROM is already in the library.</summary>
        internal static bool Has(FoundRom rom) => Entries.Any(e => e.SourceId.Equals(rom.Path, StringComparison.OrdinalIgnoreCase));

        /// <summary>Add found games (the ones not added yet that have an emulator). Returns how many were added.</summary>
        internal static int Add(IEnumerable<FoundRom> roms)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int added = 0;
            foreach (var rom in roms)
            {
                if (!rom.Playable || Has(rom)) continue;
                Entries.Add(EmulationScan.ToGame(rom, now));
                added++;
            }
            if (added > 0) Save();
            return added;
        }

        public static void Remove(string key)
        {
            if (Entries.RemoveAll(e => e.Key == key) > 0) Save();
        }

        // ── Games and emulators you add yourself ────────────────────────

        /// <summary>Emulators you added, beyond the ones Scarlett knows.</summary>
        public static List<CustomEmulator> CustomEmulators => SettingsStore.Data.CustomEmulators ??= new List<CustomEmulator>();

        internal static InstalledEmulator Installed(CustomEmulator emulator) =>
            HandAdded.Emulator(emulator.Id, emulator.Name, emulator.Exe, emulator.Arguments);

        /// <summary>Add an emulator by its program, or return the one already added for that program.</summary>
        public static CustomEmulator AddCustomEmulator(string exe)
        {
            if (CustomEmulators.FirstOrDefault(e => e.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) is CustomEmulator known) return known;
            string name = Path.GetFileNameWithoutExtension(exe);
            try
            {
                if (FileVersionInfo.GetVersionInfo(exe).ProductName is { } product && !string.IsNullOrWhiteSpace(product)) name = product.Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var added = new CustomEmulator
            {
                Id = HandAdded.NewId(exe, CustomEmulators.Select(e => e.Id)), Name = name, Exe = exe, Arguments = HandAdded.DefaultArguments,
            };
            CustomEmulators.Add(added);
            SettingsStore.Save();
            DebugLogger.Log($"[Emulation] added emulator {added.Id}: {exe}");
            return added;
        }

        /// <summary>Change what an emulator you added is started with; the games added with it follow.</summary>
        public static void SetArguments(CustomEmulator emulator, string? arguments)
        {
            emulator.Arguments = HandAdded.Arguments(arguments);
            SettingsStore.Save();
            var installed = Installed(emulator);
            bool changed = false;
            foreach (var entry in Entries.Where(e => e.ByHand && string.Equals(e.Emulator, emulator.Id, StringComparison.OrdinalIgnoreCase)))
            {
                entry.LaunchArgs = Emulators.Command(installed, entry.SourceId).Arguments;
                changed = true;
            }
            if (changed) Save();
        }

        /// <summary>Forget an emulator you added. Games added with it stay, and still start the same way.</summary>
        public static void RemoveCustomEmulator(CustomEmulator emulator)
        {
            if (CustomEmulators.Remove(emulator)) SettingsStore.Save();
        }

        /// <summary>
        /// Add a game file to the library, started with this emulator. A game already there for the same file is
        /// replaced, so this is also how its emulator is changed.
        /// </summary>
        internal static Game AddByHand(string name, EmuPlatform platform, string rom, string emulator, EmulatorCommand command)
        {
            var game = HandAdded.ToGame(name, platform, rom, emulator, command, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (Entries.FirstOrDefault(e => e.Key == game.Key) is Game old)
            {
                game.Added = old.Added;
                game.LastPlayed = old.LastPlayed;
                Entries.Remove(old);
            }
            Entries.Add(game);
            Save();
            DebugLogger.Log($"[Emulation] added by hand: {rom} with {emulator}");
            return game;
        }

        /// <summary>How a game's emulator reads in the interface: "PCSX2", "RetroArch (snes9x)", or the name of one you added.</summary>
        public static string Describe(Game game)
        {
            if (!HandAdded.IsCustom(game.Emulator)) return Emulators.Describe(game.Emulator);
            return CustomEmulators.FirstOrDefault(e => e.Id.Equals(game.Emulator, StringComparison.OrdinalIgnoreCase))?.Name
                   ?? Path.GetFileNameWithoutExtension(game.LaunchTarget);
        }

        private static void Save()
        {
            try { File.WriteAllText(PathOnDisk, JsonSerializer.Serialize(Entries, ScarlettJsonContext.Default.ListGame)); }
            catch (Exception ex) { DebugLogger.Log($"[Emulation] save failed: {ex.Message}"); }
        }

        /// <summary>
        /// Emulators and games on this device. The search runs once, off the UI thread, and its result is kept until
        /// <paramref name="again"/> asks for a fresh one. Added games are brought up to date with what it finds (an
        /// emulator that moved, box art scraped since).
        /// </summary>
        internal static Task<EmulationScanResult> ScanAsync(bool again = false)
        {
            lock (ScanGate)
            {
                if (_scan != null && !again && !_scan.IsFaulted) return _scan;
                return _scan = Task.Run(() =>
                {
                    var sw = Stopwatch.StartNew();
                    var result = EmulationScan.Run(Places());
                    DebugLogger.Log($"[Emulation] scan done in {sw.ElapsedMilliseconds} ms: {result.Emulators.Count} emulators " +
                                    $"({string.Join(", ", result.Emulators.Select(e => e.Def.Name))}), {result.Games.Count} games, " +
                                    $"{result.Games.Count(g => !g.Playable)} without an emulator");
                    Refresh(result);
                    return result;
                });
            }
        }

        /// <summary>The result of the last search if it has finished, without starting one.</summary>
        internal static EmulationScanResult? LastScan => _scan is { IsCompletedSuccessfully: true } done ? done.Result : null;

        private static void Refresh(EmulationScanResult result)
        {
            var byPath = result.Games.ToDictionary(g => g.Path, StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            foreach (var entry in Entries.ToList())
                if (entry.ByHand ? Moved(entry, result) : byPath.TryGetValue(entry.SourceId, out var rom) && EmulationScan.Update(entry, rom))
                {
                    DebugLogger.Log($"[Emulation] {entry.Name} now starts with {entry.LaunchTarget}");
                    changed = true;
                }
            if (changed) Save();
        }

        /// <summary>
        /// A game you added yourself keeps the emulator you picked. Only when that emulator's program is no longer where
        /// it was, and the search found it somewhere else, does the game follow it there.
        /// </summary>
        private static bool Moved(Game entry, EmulationScanResult result)
        {
            if (File.Exists(entry.LaunchTarget) || string.IsNullOrEmpty(entry.Emulator) || HandAdded.IsCustom(entry.Emulator)) return false;
            EmulatorCommand? command = null;
            if (Emulators.CoreOf(entry.Emulator) is string core)
            {
                if (result.Cores.FirstOrDefault(c => c.Name.Equals(core, StringComparison.OrdinalIgnoreCase)) is FoundCore found)
                    command = Emulators.Command(found.RetroArch, entry.SourceId, found.Path);
            }
            else if (result.Emulators.FirstOrDefault(e => e.Def.Id.Equals(entry.Emulator, StringComparison.OrdinalIgnoreCase)) is InstalledEmulator emulator)
                command = Emulators.Command(emulator, entry.SourceId);
            if (command == null) return false;
            entry.LaunchTarget = command.Exe;
            entry.LaunchArgs = command.Arguments;
            entry.WorkingDir = Path.GetDirectoryName(command.Exe);
            return true;
        }

        /// <summary>
        /// Search again and bring <paramref name="game"/> up to date, for a game whose emulator is no longer where it was.
        /// </summary>
        internal static async Task FindAgainAsync(Game game)
        {
            try { await ScanAsync(again: true); }
            catch (Exception ex) { DebugLogger.Log($"[Emulation] search failed: {ex.Message}"); return; }
            // The game on screen can be a copy of the saved entry.
            if (Entries.FirstOrDefault(e => e.Key == game.Key) is not Game entry || ReferenceEquals(entry, game)) return;
            game.LaunchTarget = entry.LaunchTarget;
            game.LaunchArgs = entry.LaunchArgs;
            game.WorkingDir = entry.WorkingDir;
            game.Emulator = entry.Emulator;
        }

        /// <summary>Why this game can't start, or null when its emulator and ROM are where they were.</summary>
        internal static string? Problem(Game game)
        {
            if (game.Source != GameSource.Emulated) return null;
            if (!File.Exists(game.LaunchTarget))
                return L10n.Format(game.ByHand && HandAdded.IsCustom(game.Emulator) ? "CustomEmulatorMissing" : "EmulatorMissing",
                    HandAdded.IsCustom(game.Emulator) ? Describe(game) : Emulators.Get(Emulators.BaseId(game.Emulator ?? ""))?.Name ?? Path.GetFileName(game.LaunchTarget));
            string rom = game.SourceId.Split('#')[0];
            return File.Exists(rom) ? null : L10n.Format("RomMissing", rom);
        }

        // ── Where to look on this device ────────────────────────────────

        private static EmulationPlaces Places()
        {
            var places = new EmulationPlaces
            {
                Documents = Folder(Environment.SpecialFolder.MyDocuments),
                AppData = Folder(Environment.SpecialFolder.ApplicationData),
            };
            string? profile = Folder(Environment.SpecialFolder.UserProfile);
            string? local = Folder(Environment.SpecialFolder.LocalApplicationData);

            // EmuDeck: its settings name the Emulation folder; its emulators live under its own data folder.
            foreach (var root in new[] { places.AppData, profile })
            {
                if (root == null) continue;
                places.EmuDeckSettings.Add(Path.Combine(root, "EmuDeck", "settings.ps1"));
                places.EmulatorParents.Add(Path.Combine(root, "EmuDeck", "Emulators"));
            }
            if (profile != null)
            {
                places.EmulatorParents.Add(Path.Combine(profile, "EmuDeck", "EmulationStation-DE", "Emulators"));
                foreach (var esde in new[] { "ES-DE", ".emulationstation" })
                {
                    places.MediaRoots.Add(Path.Combine(profile, esde, "downloaded_media"));
                    places.GamelistRoots.Add(Path.Combine(profile, esde, "gamelists"));
                }
                places.EmulatorParents.Add(Path.Combine(profile, "scoop", "apps"));
            }

            // Every drive's Emulation folder (EmuDeck's default layout, also on an SD card), and common install places.
            foreach (var drive in Drives())
            {
                places.RomRoots.Add(Path.Combine(drive, "Emulation", "roms"));
                places.MediaRoots.Add(Path.Combine(drive, "Emulation", "storage", "downloaded_media"));
                places.MediaRoots.Add(Path.Combine(drive, "Emulation", "tools", "downloaded_media"));
                places.GamelistRoots.Add(Path.Combine(drive, "Emulation", "storage", "es-de", "gamelists"));
                places.EmulatorParents.Add(Path.Combine(drive, "Emulation", "Emulators"));
                places.EmulatorParents.Add(Path.Combine(drive, "Emulators"));
                places.EmulatorParents.Add(drive); // C:\RetroArch-Win64, D:\Dolphin-x64
            }
            foreach (var folder in new[]
                     {
                         Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86),
                         local == null ? null : Path.Combine(local, "Programs"), places.AppData,
                     })
                if (folder != null) places.EmulatorParents.Add(folder);

            // Installers (RetroArch, Dolphin, PCSX2…) record where they put the program.
            places.EmulatorDirs.AddRange(InstalledLocations());
            return places;
        }

        private static string? Folder(Environment.SpecialFolder folder)
        {
            string path = Environment.GetFolderPath(folder);
            return string.IsNullOrEmpty(path) ? null : path;
        }

        private static IEnumerable<string> Drives()
        {
            try
            {
                return DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
                    .Select(d => d.RootDirectory.FullName).ToList();
            }
            catch (Exception ex) { DebugLogger.Log($"[Emulation] drives: {ex.Message}"); return Array.Empty<string>(); }
        }

        private static List<string> InstalledLocations()
        {
            var found = new List<string>();
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                foreach (var path in new[] { @"Software\Microsoft\Windows\CurrentVersion\Uninstall", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                {
                    try
                    {
                        using var uninstall = hive.OpenSubKey(path);
                        if (uninstall == null) continue;
                        foreach (var name in uninstall.GetSubKeyNames())
                        {
                            using var app = uninstall.OpenSubKey(name);
                            if (app?.GetValue("DisplayName") is not string display) continue;
                            if (!Emulators.All.Any(e => e.FolderHints.Any(h => display.Contains(h, StringComparison.OrdinalIgnoreCase)))) continue;
                            if (app.GetValue("InstallLocation") is string location && location.Trim('"', ' ').Length > 3)
                                found.Add(location.Trim('"', ' '));
                        }
                    }
                    catch (Exception ex) { DebugLogger.Log($"[Emulation] registry {path}: {ex.Message}"); }
                }
            return found;
        }
    }
}
