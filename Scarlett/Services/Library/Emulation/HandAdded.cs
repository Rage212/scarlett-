using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Emulated games you add yourself: a game file you pick, started with an emulator you pick, which can be one
    /// Scarlett doesn't know. Free of WinUI so it can be tested on its own.
    /// </summary>
    internal static class HandAdded
    {
        public const string DefaultArguments = "{rom}";
        private const string CustomPrefix = "custom-";

        /// <summary>True for the id of an emulator you added yourself.</summary>
        public static bool IsCustom(string? emulator) => emulator?.StartsWith(CustomPrefix, StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>
        /// The launch options as they are kept: {rom} alone when nothing is typed, and without quotes around {rom},
        /// which are added when the command is built.
        /// </summary>
        public static string Arguments(string? typed)
        {
            string text = (typed ?? "").Trim().Replace("\"{rom}\"", "{rom}");
            return text.Length == 0 ? DefaultArguments : text;
        }

        /// <summary>An id for a new emulator from its program's name ("custom-mesen"), numbered when that one is taken.</summary>
        public static string NewId(string exe, IEnumerable<string> taken)
        {
            var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            string name = new string(Path.GetFileNameWithoutExtension(exe).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            string id = CustomPrefix + (name.Length == 0 ? "emulator" : name);
            if (!used.Contains(id)) return id;
            for (int n = 2; ; n++)
                if (!used.Contains($"{id}-{n}")) return $"{id}-{n}";
        }

        /// <summary>An emulator you added, as the scan's kind of emulator, so its command line is built the same way.</summary>
        public static InstalledEmulator Emulator(string id, string name, string exe, string? arguments) =>
            new(new EmulatorDef(id, name, new[] { Path.GetFileName(exe) }, Array.Empty<string>(), Arguments(arguments)), exe);

        /// <summary>
        /// The system a game file is most likely for. With an emulator (or a RetroArch core, "retroarch:snes9x") that
        /// Scarlett knows, one of the systems it runs. Otherwise the system its folder is named after ("roms\snes"), or
        /// the one its file type belongs to; a file type many systems share (.iso, .zip) says nothing.
        /// </summary>
        public static EmuPlatform GuessPlatform(string file, string? emulator = null)
        {
            if (emulator != null)
            {
                string id = Emulators.BaseId(emulator);
                string? core = Emulators.CoreOf(emulator);
                var runs = EmuPlatforms.All.Where(p => core != null
                    ? p.Cores.Contains(core, StringComparer.OrdinalIgnoreCase)
                    : p.Emulators.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList();
                if (runs.Count > 0) return runs.FirstOrDefault(p => p.Accepts(file)) ?? runs[0];
            }
            string folder = Path.GetFileName(Path.GetDirectoryName(file) ?? "");
            if (folder.Length > 0 && EmuPlatforms.FromFolder(folder) is EmuPlatform named) return named;
            var accepts = EmuPlatforms.All.Where(p => p.Accepts(file)).ToList();
            return accepts.Count is 1 or 2 ? accepts[0] : EmuPlatforms.Other;
        }

        /// <summary>
        /// The RetroArch core to offer first for a game file, out of the ones installed: one that runs the file's likely
        /// system, else one that runs any system with this file type, else the first. Null when no core is installed.
        /// </summary>
        public static string? GuessCore(string file, IReadOnlyCollection<string> installed)
        {
            if (installed.Count == 0) return null;
            bool Has(string core) => installed.Contains(core, StringComparer.OrdinalIgnoreCase);
            var likely = GuessPlatform(file);
            return likely.Cores.FirstOrDefault(Has)
                   ?? EmuPlatforms.All.Where(p => p.Accepts(file)).SelectMany(p => p.Cores).FirstOrDefault(Has)
                   ?? installed.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).First();
        }

        /// <summary>The library entry for a game you added yourself. A search for emulators leaves it as you set it.</summary>
        public static Game ToGame(string name, EmuPlatform platform, string rom, string emulator, EmulatorCommand command, long added)
        {
            var game = EmulationScan.ToGame(new FoundRom(name, platform, rom, "", emulator, command, null), added);
            game.ByHand = true;
            return game;
        }
    }
}
