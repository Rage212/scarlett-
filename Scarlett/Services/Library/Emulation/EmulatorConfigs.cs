using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>One game in a RetroArch playlist.</summary>
    internal sealed record PlaylistItem(string Path, string Label, string? CorePath, string? Database);

    /// <summary>A game folder an emulator was told to list.</summary>
    internal sealed record GameFolder(string Path, bool Recursive);

    /// <summary>
    /// Readers for the files emulators and EmuDeck keep their setup in. Each takes the file's text (or bytes) and
    /// returns nothing rather than throwing when the content isn't what it expects.
    /// </summary>
    internal static partial class EmulatorConfigs
    {
        // ── INI (Dolphin, PCSX2, DuckStation, PPSSPP) ──────────────────

        /// <summary>
        /// Section → key → values, in file order. Keys may repeat (PCSX2 and DuckStation write one
        /// "RecursivePaths = …" line per folder). Names compare without case.
        /// </summary>
        public static Dictionary<string, List<KeyValuePair<string, string>>> Ini(string text)
        {
            var sections = new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase);
            var current = sections[""] = new();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line[0] is ';' or '#') continue;
                if (line[0] == '[' && line[^1] == ']')
                {
                    string name = line[1..^1].Trim();
                    if (!sections.TryGetValue(name, out current!)) current = sections[name] = new();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                current.Add(new(line[..eq].Trim(), line[(eq + 1)..].Trim().Trim('"')));
            }
            return sections;
        }

        private static IEnumerable<string> Values(Dictionary<string, List<KeyValuePair<string, string>>> ini, string section, string key) =>
            ini.TryGetValue(section, out var entries)
                ? entries.Where(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && e.Value.Length > 0).Select(e => e.Value)
                : Enumerable.Empty<string>();

        /// <summary>Dolphin.ini: [General] ISOPath0…N, searched with their subfolders when RecursiveISOPaths is on.</summary>
        public static List<GameFolder> DolphinGameFolders(string dolphinIni)
        {
            var ini = Ini(dolphinIni);
            bool recursive = Values(ini, "General", "RecursiveISOPaths").FirstOrDefault()?.Equals("True", StringComparison.OrdinalIgnoreCase) ?? false;
            if (!ini.TryGetValue("General", out var general)) return new();
            return general.Where(e => e.Key.StartsWith("ISOPath", StringComparison.OrdinalIgnoreCase)
                                      && !e.Key.Equals("ISOPaths", StringComparison.OrdinalIgnoreCase) && e.Value.Length > 0)
                .Select(e => new GameFolder(Windows(e.Value), recursive)).ToList();
        }

        /// <summary>PCSX2.ini and DuckStation's settings.ini: [GameList] Paths and RecursivePaths, one line per folder.</summary>
        public static List<GameFolder> GameListFolders(string iniText)
        {
            var ini = Ini(iniText);
            return Values(ini, "GameList", "RecursivePaths").Select(p => new GameFolder(Windows(p), true))
                .Concat(Values(ini, "GameList", "Paths").Select(p => new GameFolder(Windows(p), false))).ToList();
        }

        /// <summary>ppsspp.ini: the folder its game browser was left in.</summary>
        public static List<GameFolder> PpssppGameFolders(string iniText)
        {
            var ini = Ini(iniText);
            return Values(ini, "General", "CurrentDirectory").Where(p => !p.StartsWith("ms:", StringComparison.OrdinalIgnoreCase))
                .Select(p => new GameFolder(Windows(p), false)).ToList();
        }

        /// <summary>ppsspp.ini: games played lately ([Recent] FileName0…).</summary>
        public static List<string> PpssppRecent(string iniText) =>
            Ini(iniText).TryGetValue("Recent", out var recent)
                ? recent.Where(e => e.Key.StartsWith("FileName", StringComparison.OrdinalIgnoreCase) && e.Value.Length > 0).Select(e => Windows(e.Value)).ToList()
                : new();

        // ── RetroArch ───────────────────────────────────────────────────

        /// <summary>
        /// A RetroArch playlist (.lpl): the JSON format, or the older one of six lines per game
        /// (path, label, core path, core name, crc, database). "DETECT" means "no core chosen".
        /// </summary>
        public static List<PlaylistItem> RetroArchPlaylist(string text, out string? defaultCore)
        {
            defaultCore = null;
            var items = new List<PlaylistItem>();
            text = text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            if (text.StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                    defaultCore = Core(Str(doc.RootElement, "default_core_path"));
                    if (!doc.RootElement.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array) return items;
                    foreach (var item in list.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object || Str(item, "path") is not { Length: > 0 } path) continue;
                        items.Add(new PlaylistItem(Windows(path), Str(item, "label") ?? "", Core(Str(item, "core_path")), Str(item, "db_name")));
                    }
                }
                catch (JsonException) { }
                return items;
            }
            var lines = text.Split('\n').Select(l => l.Trim('\r', ' ')).ToArray();
            for (int i = 0; i + 5 < lines.Length; i += 6)
                if (lines[i].Length > 0)
                    items.Add(new PlaylistItem(Windows(lines[i]), lines[i + 1], Core(lines[i + 2]), lines[i + 5]));
            return items;
        }

        private static string? Core(string? path) =>
            string.IsNullOrWhiteSpace(path) || path.Equals("DETECT", StringComparison.OrdinalIgnoreCase) ? null : Windows(path);

        private static string? Str(JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        /// <summary>
        /// A folder setting from retroarch.cfg (playlist_directory, libretro_directory, thumbnails_directory), or null to
        /// use RetroArch's default. A leading ":" stands for the folder RetroArch runs from.
        /// </summary>
        public static string? RetroArchFolder(string cfg, string key, string installDir)
        {
            foreach (var raw in cfg.Split('\n'))
            {
                var line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0 || !line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                var value = line[(eq + 1)..].Trim().Trim('"');
                if (value.Length == 0 || value.Equals("default", StringComparison.OrdinalIgnoreCase)) return null;
                if (value.StartsWith(':')) value = Path.Combine(installDir, value[1..].TrimStart('\\', '/'));
                return Windows(value);
            }
            return null;
        }

        // ── EmuDeck ─────────────────────────────────────────────────────

        [GeneratedRegex(@"^\s*\$(\w+)\s*=\s*[""']([^""']*)[""']", RegexOptions.Multiline)]
        private static partial Regex PowerShellAssignment();

        /// <summary>EmuDeck's settings.ps1: lines such as $emulationPath="D:\Emulation". Names compare without case.</summary>
        public static Dictionary<string, string> EmuDeckSettings(string ps1)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in PowerShellAssignment().Matches(ps1)) values[m.Groups[1].Value] = m.Groups[2].Value;
            return values;
        }

        // ── Cemu, RPCS3, Ryujinx, xemu ──────────────────────────────────

        /// <summary>Cemu's settings.xml: the GamePaths entries.</summary>
        public static List<GameFolder> CemuGameFolders(string settingsXml)
        {
            try
            {
                return XDocument.Parse(settingsXml).Descendants("GamePaths").Elements("Entry")
                    .Select(e => e.Value.Trim()).Where(p => p.Length > 0).Select(p => new GameFolder(Windows(p), true)).ToList();
            }
            catch (System.Xml.XmlException) { return new(); }
        }

        /// <summary>A Wii U game's title from its meta\meta.xml (the English long name, on one line), or null.</summary>
        public static string? WiiUTitle(string metaXml)
        {
            try
            {
                var root = XDocument.Parse(metaXml).Root;
                var name = root?.Element("longname_en")?.Value ?? root?.Element("shortname_en")?.Value;
                name = name == null ? null : Regex.Replace(name, @"\s+", " ").Trim();
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch (System.Xml.XmlException) { return null; }
        }

        /// <summary>RPCS3's games.yml: one "SERIAL: C:/path/to/game/" line per game it knows.</summary>
        public static List<string> Rpcs3GameFolders(string gamesYml)
        {
            var folders = new List<string>();
            foreach (var raw in gamesYml.Split('\n'))
            {
                var line = raw.Trim();
                int colon = line.IndexOf(": ", StringComparison.Ordinal);
                if (colon <= 0 || line[0] == '#') continue;
                var path = line[(colon + 2)..].Trim().Trim('"', '\'');
                if (path.Length > 0) folders.Add(Windows(path).TrimEnd('\\'));
            }
            return folders;
        }

        /// <summary>A PlayStation game's title from its PARAM.SFO, or null.</summary>
        public static string? SfoTitle(byte[] sfo)
        {
            // Header: magic "\0PSF", version, key table offset, data table offset, entry count; then 16-byte index entries.
            if (sfo.Length < 20 || sfo[0] != 0 || sfo[1] != (byte)'P' || sfo[2] != (byte)'S' || sfo[3] != (byte)'F') return null;
            uint keys = BitConverter.ToUInt32(sfo, 8), data = BitConverter.ToUInt32(sfo, 12), count = BitConverter.ToUInt32(sfo, 16);
            if (count > 256) return null;
            for (int i = 0; i < count; i++)
            {
                int entry = 20 + i * 16;
                if (entry + 16 > sfo.Length) return null;
                long keyAt = keys + BitConverter.ToUInt16(sfo, entry);
                uint length = BitConverter.ToUInt32(sfo, entry + 4);
                long valueAt = data + BitConverter.ToUInt32(sfo, entry + 12);
                if (keyAt + 5 > sfo.Length || valueAt + length > sfo.Length || length > 512) continue;
                if (Encoding.ASCII.GetString(sfo, (int)keyAt, 5) != "TITLE" || (keyAt + 5 < sfo.Length && sfo[keyAt + 5] != 0)) continue;
                var title = Encoding.UTF8.GetString(sfo, (int)valueAt, (int)length).TrimEnd('\0');
                title = Regex.Replace(title, @"\s+", " ").Trim();
                return title.Length > 0 ? title : null;
            }
            return null;
        }

        /// <summary>Ryujinx's Config.json: its game_dirs list.</summary>
        public static List<GameFolder> RyujinxGameFolders(string configJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(configJson, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (!doc.RootElement.TryGetProperty("game_dirs", out var dirs) || dirs.ValueKind != JsonValueKind.Array) return new();
                return dirs.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.String).Select(d => d.GetString()!)
                    .Where(d => d.Length > 0).Select(d => new GameFolder(Windows(d), true)).ToList();
            }
            catch (JsonException) { return new(); }
        }

        /// <summary>xemu.toml: the folder of the disc it last had in the drive ([sys.files] dvd_path).</summary>
        public static List<GameFolder> XemuGameFolders(string toml)
        {
            foreach (var raw in toml.Split('\n'))
            {
                var line = raw.Trim();
                if (!line.StartsWith("dvd_path", StringComparison.OrdinalIgnoreCase)) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                var path = Windows(line[(eq + 1)..].Trim().Trim('"', '\'').Replace(@"\\", @"\"));
                var dir = path.Length > 0 ? Path.GetDirectoryName(path) : null;
                if (!string.IsNullOrEmpty(dir)) return new() { new GameFolder(dir, false) };
            }
            return new();
        }

        // ── GameCube or Wii? ───────────────────────────────────────────

        /// <summary>
        /// Whether a disc image in a Dolphin game folder is a GameCube or a Wii game ("gc" / "wii"), from the start of the
        /// file. Dolphin lists both in the same folders, and both use .iso, .rvz, .gcz, .wia and .ciso.
        /// </summary>
        /// <param name="head">The file's first bytes: 0x8020 for .ciso, 0x60 for the rest, or fewer if the file is short.</param>
        public static string? DolphinPlatform(string extension, byte[] head, long fileLength)
        {
            switch (extension.ToLowerInvariant())
            {
                case ".wbfs" or ".wad":
                    return "wii";
                case ".gcm":
                    return "gc";
                case ".rvz" or ".wia":
                    // After the 0x48-byte file header: disc type, big-endian (1 GameCube, 2 Wii).
                    if (head.Length < 0x4C) return null;
                    return head[0x4B] switch { 1 => "gc", 2 => "wii", _ => null };
                case ".gcz":
                    // Magic 0xB10BC001, then the sub-type, little-endian (0 GameCube, 1 Wii).
                    if (head.Length < 8 || BitConverter.ToUInt32(head, 0) != 0xB10BC001) return null;
                    return head[4] switch { 0 => "gc", 1 => "wii", _ => null };
                case ".ciso":
                    return DiscMagic(head, 0x8000) ?? BySize(fileLength);
                case ".iso":
                    return DiscMagic(head, 0) ?? BySize(fileLength);
                default:
                    return null;
            }
        }

        private static string? DiscMagic(byte[] head, int at)
        {
            if (head.Length >= at + 0x1C && head[at + 0x18] == 0x5D && head[at + 0x19] == 0x1C && head[at + 0x1A] == 0x9E && head[at + 0x1B] == 0xA3) return "wii";
            if (head.Length >= at + 0x20 && head[at + 0x1C] == 0xC2 && head[at + 0x1D] == 0x33 && head[at + 0x1E] == 0x9F && head[at + 0x1F] == 0x3D) return "gc";
            return null;
        }

        // A GameCube disc holds 1,459,978,240 bytes; anything larger is a Wii disc.
        private static string? BySize(long length) => length <= 0 ? null : length <= 1_459_978_240 ? "gc" : "wii";

        /// <summary>Emulators write paths with either slash; Scarlett compares and launches with backslashes.</summary>
        public static string Windows(string path) => path.Trim().Replace('/', '\\');
    }
}
