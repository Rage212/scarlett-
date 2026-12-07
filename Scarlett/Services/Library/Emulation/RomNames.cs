using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Library
{
    /// <summary>Turns ROM file names into game names, and picks the files in a ROM folder that are games.</summary>
    internal static partial class RomNames
    {
        [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]")]
        private static partial Regex Tags();

        [GeneratedRegex(@"[\(\[]\s*(disc|disk|cd|side)\s*([0-9]+|[a-d])\b[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
        private static partial Regex DiscTag();

        [GeneratedRegex(@"^(.*?), (The|A|An|Les|Le|La|Der|Die|Das|El|Los|Las)(?=$| - |: )", RegexOptions.IgnoreCase)]
        private static partial Regex TrailingArticle();

        [GeneratedRegex(@"\s{2,}")]
        private static partial Regex Spaces();

        /// <summary>
        /// "Legend of Zelda, The - Ocarina of Time (USA) (Rev 2).z64" → "The Legend of Zelda: Ocarina of Time".
        /// Region, revision and dump tags go; a disc number stays ("Final Fantasy VII (Disc 2)").
        /// </summary>
        public static string Clean(string fileName)
        {
            string name = StripExtension(Path.GetFileName(fileName.TrimEnd('\\', '/')));
            string? disc = DiscTag().Match(name) is { Success: true } m ? $"Disc {m.Groups[2].Value.ToUpperInvariant()}" : null;
            name = Tags().Replace(name, "");
            name = name.Replace('_', ' ');
            // A full stop at the end is part of the name ("Super Mario Bros.").
            name = Spaces().Replace(name, " ").TrimStart(' ', '-', '.').TrimEnd(' ', '-');
            var article = TrailingArticle().Match(name);
            if (article.Success)
                name = article.Groups[2].Value + " " + article.Groups[1].Value + name[article.Length..];
            name = name.Replace(" - ", ": ");
            if (name.Length == 0) name = StripExtension(Path.GetFileName(fileName));
            return disc == null ? name : $"{name} ({disc})";
        }

        private static readonly HashSet<string> DoubleExtensions = new(StringComparer.OrdinalIgnoreCase) { ".nkit", ".dec", ".tar" };

        private static string StripExtension(string file)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            // "Game.nkit.iso", "Game.tar.gz"
            return DoubleExtensions.Contains(Path.GetExtension(name)) ? Path.GetFileNameWithoutExtension(name) : name;
        }

        /// <summary>
        /// The file name RetroArch and the public libretro thumbnail set use for a game: its label with the
        /// characters that can't be in a file name replaced by underscores.
        /// </summary>
        public static string ThumbnailName(string label)
        {
            var sb = new StringBuilder(label.Length);
            foreach (char c in label) sb.Append("&*/:`<>?\\|\"".Contains(c) ? '_' : c);
            return sb.ToString();
        }

        /// <summary>
        /// The games among a ROM folder's files. Tracks of a disc image (.bin files named by a .cue, .gdi or .ccd)
        /// and the discs of a multi-disc playlist (.m3u) are left out, so each game is listed once, as the file an
        /// emulator is given.
        /// </summary>
        /// <param name="files">Full paths in one system's folder (any depth).</param>
        /// <param name="platform">Says which file types are games.</param>
        /// <param name="readLines">Reads a small text file (cue sheets and playlists); returns nothing when it can't.</param>
        public static List<string> Launchable(IEnumerable<string> files, EmuPlatform platform, Func<string, IEnumerable<string>> readLines)
        {
            var candidates = files.Where(platform.Accepts).ToList();
            var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in candidates)
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is not (".cue" or ".gdi" or ".m3u" or ".ccd" or ".mds")) continue;
                string dir = Path.GetDirectoryName(file) ?? "";
                if (ext is ".ccd" or ".mds")
                {
                    // CloneCD and Alcohol images keep their data beside the sheet, under the same name.
                    foreach (var data in new[] { ".img", ".sub", ".mdf", ".bin" })
                        covered.Add(Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + data));
                    continue;
                }
                IEnumerable<string> lines;
                try { lines = readLines(file).Take(400).ToList(); }
                catch (Exception) { continue; }
                foreach (var raw in lines)
                {
                    string? referenced = ext switch
                    {
                        ".cue" => CueFile(raw),
                        ".gdi" => GdiFile(raw),
                        _ => raw.Trim() is { Length: > 0 } line && !line.StartsWith('#') ? line : null,
                    };
                    if (string.IsNullOrEmpty(referenced)) continue;
                    try { covered.Add(Path.GetFullPath(Path.Combine(dir, referenced))); }
                    catch (Exception) { /* not a usable path */ }
                }
            }

            return candidates.Where(f => !covered.Contains(SafeFullPath(f)))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string SafeFullPath(string path)
        {
            try { return Path.GetFullPath(path); }
            catch (Exception) { return path; }
        }

        /// <summary>The file named by a cue sheet line: FILE "Track 01.bin" BINARY.</summary>
        private static string? CueFile(string line)
        {
            line = line.Trim();
            if (!line.StartsWith("FILE", StringComparison.OrdinalIgnoreCase)) return null;
            int open = line.IndexOf('"'), close = line.LastIndexOf('"');
            if (open >= 0 && close > open) return line[(open + 1)..close];
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 ? parts[1] : null;
        }

        /// <summary>The file named by a GD-ROM index line: 3 45000 4 2352 "track03.bin" 0.</summary>
        private static string? GdiFile(string line)
        {
            line = line.Trim();
            int open = line.IndexOf('"'), close = line.LastIndexOf('"');
            if (open >= 0 && close > open) return line[(open + 1)..close];
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 5 ? parts[4] : null;
        }
    }
}
