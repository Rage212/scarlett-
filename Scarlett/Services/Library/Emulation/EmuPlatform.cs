using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// A system that emulators run games for.
    /// </summary>
    /// <param name="Id">Scarlett's id, which is also the usual ROM folder name (EmuDeck and ES-DE use these).</param>
    /// <param name="Template">The drawing its games are shown in: an id in <see cref="CartridgeTemplates"/>.</param>
    /// <param name="Folders">Other ROM folder names that mean this system.</param>
    /// <param name="Extensions">File types that are games for this system when found in its folder (lower case, with the dot).</param>
    /// <param name="Libretro">RetroArch's name for the system: its playlists, thumbnail folders and the public thumbnail set use it.</param>
    /// <param name="Emulators">Standalone emulators that run it, best first.</param>
    /// <param name="Cores">RetroArch cores that run it, best first (without "_libretro.dll").</param>
    internal sealed record EmuPlatform(
        string Id, string Name, string Template,
        string[] Folders, string[] Extensions, string? Libretro, string[] Emulators, string[] Cores)
    {
        public bool Accepts(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());
    }

    internal static class EmuPlatforms
    {
        private static readonly string[] Zip = { ".zip", ".7z" };
        private static readonly string[] Disc = { ".cue", ".chd", ".iso", ".m3u", ".ccd", ".mds", ".img", ".bin" };
        private static readonly string[] None = Array.Empty<string>();

        private static string[] With(string[] more, params string[] own) => own.Concat(more).ToArray();

        public static readonly IReadOnlyList<EmuPlatform> All = new EmuPlatform[]
        {
            // Nintendo
            new("nes", "Nintendo Entertainment System", "nes",
                new[] { "famicom", "fds" }, With(Zip, ".nes", ".unf", ".unif", ".fds"), "Nintendo - Nintendo Entertainment System",
                None, new[] { "mesen", "nestopia", "fceumm" }),
            new("snes", "Super Nintendo", "snes",
                new[] { "sfc", "snesna", "superfamicom" }, With(Zip, ".sfc", ".smc", ".swc", ".fig", ".bs"), "Nintendo - Super Nintendo Entertainment System",
                None, new[] { "snes9x", "bsnes", "bsnes_hd_beta", "snes9x2010" }),
            new("n64", "Nintendo 64", "n64",
                None, With(Zip, ".z64", ".n64", ".v64"), "Nintendo - Nintendo 64",
                None, new[] { "mupen64plus_next", "parallel_n64" }),
            new("gb", "Game Boy", "gb",
                None, With(Zip, ".gb"), "Nintendo - Game Boy",
                new[] { "mgba" }, new[] { "gambatte", "sameboy", "mgba" }),
            new("gbc", "Game Boy Color", "gbc",
                None, With(Zip, ".gbc", ".gb"), "Nintendo - Game Boy Color",
                new[] { "mgba" }, new[] { "gambatte", "sameboy", "mgba" }),
            new("gba", "Game Boy Advance", "gba",
                None, With(Zip, ".gba"), "Nintendo - Game Boy Advance",
                new[] { "mgba" }, new[] { "mgba", "vba_next", "vbam" }),
            new("nds", "Nintendo DS", "ds",
                new[] { "ds" }, With(Zip, ".nds"), "Nintendo - Nintendo DS",
                new[] { "melonds" }, new[] { "melondsds", "melonds", "desmume" }),
            new("n3ds", "Nintendo 3DS", "3ds",
                new[] { "3ds" }, new[] { ".3ds", ".3dsx", ".cci", ".cxi", ".zcci", ".zcxi", ".z3dsx", ".app" }, "Nintendo - Nintendo 3DS",
                new[] { "azahar" }, new[] { "citra" }),
            new("gc", "GameCube", "case-black",
                new[] { "gamecube" }, new[] { ".iso", ".gcm", ".gcz", ".rvz", ".ciso", ".wia", ".m3u" }, "Nintendo - GameCube",
                new[] { "dolphin" }, new[] { "dolphin" }),
            new("wii", "Wii", "case-white",
                None, new[] { ".iso", ".wbfs", ".rvz", ".gcz", ".ciso", ".wia", ".wad", ".m3u" }, "Nintendo - Wii",
                new[] { "dolphin" }, new[] { "dolphin" }),
            new("wiiu", "Wii U", "case-blue",
                None, new[] { ".wua", ".wud", ".wux", ".rpx" }, "Nintendo - Wii U",
                new[] { "cemu" }, None),
            new("switch", "Nintendo Switch", "switch",
                None, new[] { ".nsp", ".xci", ".nca", ".nso", ".nro" }, null,
                new[] { "ryujinx", "yuzu" }, None),

            // Sony
            new("psx", "PlayStation", "jewel",
                new[] { "ps1", "playstation" }, With(Disc, ".pbp", ".ecm"), "Sony - PlayStation",
                new[] { "duckstation" }, new[] { "swanstation", "mednafen_psx_hw", "mednafen_psx", "pcsx_rearmed" }),
            new("ps2", "PlayStation 2", "case-black",
                new[] { "playstation2" }, new[] { ".iso", ".chd", ".cso", ".zso", ".gz", ".bin", ".mdf", ".nrg", ".img", ".cue", ".m3u" }, "Sony - PlayStation 2",
                new[] { "pcsx2" }, new[] { "pcsx2" }),
            new("ps3", "PlayStation 3", "case-clear",
                new[] { "playstation3" }, None, "Sony - PlayStation 3",
                new[] { "rpcs3" }, None),
            new("psp", "PlayStation Portable", "umd",
                None, new[] { ".iso", ".cso", ".pbp", ".chd" }, "Sony - PlayStation Portable",
                new[] { "ppsspp" }, new[] { "ppsspp" }),

            // Sega
            new("genesis", "Sega Genesis", "genesis",
                new[] { "megadrive", "megadrivejp" }, With(Zip, ".md", ".gen", ".smd", ".bin", ".sgd"), "Sega - Mega Drive - Genesis",
                None, new[] { "genesis_plus_gx", "picodrive", "blastem" }),
            new("mastersystem", "Sega Master System", "sms",
                new[] { "sms" }, With(Zip, ".sms"), "Sega - Master System - Mark III",
                None, new[] { "genesis_plus_gx", "picodrive", "smsplus" }),
            new("gamegear", "Sega Game Gear", "mini",
                new[] { "gg" }, With(Zip, ".gg"), "Sega - Game Gear",
                None, new[] { "genesis_plus_gx", "gearsystem", "smsplus" }),
            new("sega32x", "Sega 32X", "genesis",
                new[] { "sega32xjp", "sega32xna" }, With(Zip, ".32x", ".bin"), "Sega - 32X",
                None, new[] { "picodrive" }),
            new("segacd", "Sega CD", "jewel",
                new[] { "megacd", "megacdjp" }, Disc, "Sega - Mega-CD - Sega CD",
                None, new[] { "genesis_plus_gx", "picodrive" }),
            new("saturn", "Sega Saturn", "jewel",
                new[] { "saturnjp" }, Disc, "Sega - Saturn",
                None, new[] { "mednafen_saturn", "kronos", "yabasanshiro", "yabause" }),
            new("dreamcast", "Sega Dreamcast", "jewel-white",
                new[] { "dc" }, new[] { ".gdi", ".cdi", ".chd", ".cue", ".m3u" }, "Sega - Dreamcast",
                new[] { "flycast" }, new[] { "flycast" }),

            // Microsoft
            new("xbox", "Xbox", "case-darkgreen",
                None, new[] { ".iso" }, "Microsoft - Xbox",
                new[] { "xemu" }, None),
            new("xbox360", "Xbox 360", "case-green",
                None, new[] { ".iso", ".xex", ".zar" }, "Microsoft - Xbox 360",
                new[] { "xenia" }, None),

            // Others
            new("arcade", "Arcade", "arcade",
                new[] { "mame", "fbneo", "fba", "cps", "cps1", "cps2", "cps3" }, Zip, "MAME",
                new[] { "mame" }, new[] { "mame", "fbneo", "mame2003_plus", "mame2010" }),
            new("neogeo", "Neo Geo", "arcade",
                None, Zip, "SNK - Neo Geo",
                None, new[] { "fbneo", "geolith", "mame" }),
            new("pcengine", "PC Engine / TurboGrafx-16", "hucard",
                new[] { "tg16", "turbografx16", "supergrafx" }, With(Zip, ".pce", ".sgx"), "NEC - PC Engine - TurboGrafx 16",
                None, new[] { "mednafen_pce", "mednafen_pce_fast", "mednafen_supergrafx" }),
            new("pcenginecd", "PC Engine CD", "jewel",
                new[] { "tg-cd", "turbografxcd" }, Disc, "NEC - PC Engine CD - TurboGrafx-CD",
                None, new[] { "mednafen_pce", "mednafen_pce_fast" }),
            new("atari2600", "Atari 2600", "atari",
                None, With(Zip, ".a26", ".bin"), "Atari - 2600",
                None, new[] { "stella", "stella2014" }),
            new("atari7800", "Atari 7800", "atari",
                None, With(Zip, ".a78", ".bin"), "Atari - 7800",
                None, new[] { "prosystem" }),
            new("atarilynx", "Atari Lynx", "mini-grey",
                new[] { "lynx" }, With(Zip, ".lnx"), "Atari - Lynx",
                None, new[] { "handy", "mednafen_lynx" }),
            new("ngp", "Neo Geo Pocket", "mini",
                new[] { "ngpc" }, With(Zip, ".ngp", ".ngc", ".ngpc"), "SNK - Neo Geo Pocket Color",
                None, new[] { "mednafen_ngp", "race" }),
            new("wonderswan", "WonderSwan", "mini-grey",
                new[] { "wonderswancolor" }, With(Zip, ".ws", ".wsc"), "Bandai - WonderSwan Color",
                None, new[] { "mednafen_wswan" }),
            new("virtualboy", "Virtual Boy", "mini-grey",
                None, With(Zip, ".vb", ".vboy"), "Nintendo - Virtual Boy",
                None, new[] { "mednafen_vb" }),
            new("3do", "3DO", "jewel",
                None, Disc, "The 3DO Company - 3DO",
                None, new[] { "opera" }),
        };

        /// <summary>A game whose system isn't known (a RetroArch playlist for a system Scarlett has no entry for).</summary>
        public static readonly EmuPlatform Other = new("other", "Emulated", "cart",
            None, None, null, None, None);

        private static readonly Dictionary<string, EmuPlatform> ById = Index(p => new[] { p.Id });
        private static readonly Dictionary<string, EmuPlatform> ByFolder = Index(p => p.Folders.Prepend(p.Id));
        private static readonly Dictionary<string, EmuPlatform> ByLibretro = Index(p => p.Libretro == null ? None : new[] { p.Libretro });

        private static Dictionary<string, EmuPlatform> Index(Func<EmuPlatform, IEnumerable<string>> keys)
        {
            var map = new Dictionary<string, EmuPlatform>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in All)
                foreach (var key in keys(p)) map.TryAdd(key, p);
            return map;
        }

        /// <summary>The platform with this id; an unknown or missing id gives <see cref="Other"/>.</summary>
        public static EmuPlatform Get(string? id) => id != null && ById.TryGetValue(id, out var p) ? p : Other;

        /// <summary>The platform a ROM folder such as "psx" or "megadrive" holds games for, or null.</summary>
        public static EmuPlatform? FromFolder(string folderName) => ByFolder.GetValueOrDefault(folderName.Trim());

        /// <summary>
        /// The platform a RetroArch playlist is for, from its database name or file name
        /// ("Sony - PlayStation 2.lpl"), or null.
        /// </summary>
        public static EmuPlatform? FromLibretro(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            if (name.EndsWith(".lpl", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (ByLibretro.TryGetValue(name, out var p)) return p;
            // Arcade sets come under many names ("MAME 2003-Plus", "FBNeo - Arcade Games").
            if (name.StartsWith("MAME", StringComparison.OrdinalIgnoreCase) || name.StartsWith("FBNeo", StringComparison.OrdinalIgnoreCase))
                return ById["arcade"];
            return name switch
            {
                "Nintendo - Game Boy Color" => ById["gbc"],
                "SNK - Neo Geo Pocket" => ById["ngp"],
                "Bandai - WonderSwan" => ById["wonderswan"],
                "Nintendo - Family Computer Disk System" => ById["nes"],
                "Nintendo - Satellaview" or "Nintendo - Sufami Turbo" => ById["snes"],
                "NEC - PC Engine SuperGrafx" => ById["pcengine"],
                "Nintendo - Nintendo DSi" => ById["nds"],
                _ => null,
            };
        }
    }
}
