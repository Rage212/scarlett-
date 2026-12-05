using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Scarlett.Models
{
    internal enum ThemeRole { Background, Accent, Panel, Card, Text, Button, Focus }

    internal sealed record ThemePalette(uint Background, uint Accent, uint Panel, uint Card, uint Text, uint Button, uint Focus)
    {
        internal static readonly ThemePalette Original = new(0x111412, 0x9CDDB3, 0x181B1A, 0x2A2E31, 0xFFFFFF, 0xF2F2F2, 0xFFFFFF);
        internal static readonly (string Id, string Name, ThemePalette Palette)[] BuiltIns =
        {
            ("original", "Original Scarlett", Original),
            ("xbox", "Xbox", new(0x0A0A0A, 0x80DB77, 0x171917, 0x252925, 0xF5F7F5, 0x107C10, 0x90EF82)),
            ("steamos", "SteamOS", new(0x0E1829, 0x78BAFF, 0x152338, 0x20314A, 0xEDF5FF, 0x3979BC, 0x9BCCFF)),
            ("oled", "OLED", new(0x000000, 0xD1D1D1, 0x101010, 0x202020, 0xFAFAFA, 0xE6E6E6, 0xFFFFFF)),
            ("scarlet", "Scarlet", new(0x10090C, 0xFF819D, 0x21131A, 0x312029, 0xFFF1F5, 0xAE2447, 0xFF98AE)),
            ("midnight", "Midnight", new(0x110D21, 0xB2A8FF, 0x1E1734, 0x2B234A, 0xF5EFFF, 0x6259AB, 0xB7C5FF)),
        };

        internal uint Get(ThemeRole role) => role switch
        {
            ThemeRole.Background => Background, ThemeRole.Accent => Accent, ThemeRole.Panel => Panel,
            ThemeRole.Card => Card, ThemeRole.Text => Text, ThemeRole.Button => Button, _ => Focus,
        };

        internal ThemePalette With(ThemeRole role, uint rgb) => role switch
        {
            ThemeRole.Background => this with { Background = rgb }, ThemeRole.Accent => this with { Accent = rgb },
            ThemeRole.Panel => this with { Panel = rgb }, ThemeRole.Card => this with { Card = rgb },
            ThemeRole.Text => this with { Text = rgb }, ThemeRole.Button => this with { Button = rgb }, _ => this with { Focus = rgb },
        };

        internal uint ButtonText => Contrast(Button, 0xFFFFFF) >= Contrast(Button, 0) ? 0xFFFFFFu : 0u;
        internal uint ReadableAccent => Contrast(Accent, Background) >= 4.5 && Contrast(Accent, Panel) >= 4.5 &&
            Contrast(Accent, Card) >= 4.5 ? Accent : Text;

        internal bool IsReadable
        {
            get
            {
                foreach (var surface in new[] { Background, Panel, Card })
                    if (Contrast(Text, surface) < 4.5 || Contrast(Focus, surface) < 3) return false;
                return true;
            }
        }

        internal static double Contrast(uint a, uint b)
        {
            static double Channel(uint part)
            {
                double x = part / 255.0;
                return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4);
            }
            static double Light(uint c) => .2126 * Channel((c >> 16) & 255) + .7152 * Channel((c >> 8) & 255) + .0722 * Channel(c & 255);
            double x = Light(a), y = Light(b);
            return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
        }

        internal static string Hex(uint rgb) => $"#{rgb:X6}";
        internal static bool TryColor(string? input, out uint rgb)
        {
            rgb = 0;
            if (input?.Length != 7 || input[0] != '#') return false;
            return uint.TryParse(input.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb);
        }

        internal string ToJson()
        {
            var fields = new Dictionary<string, string>();
            foreach (ThemeRole role in Enum.GetValues<ThemeRole>()) fields[role.ToString().ToLowerInvariant()] = Hex(Get(role));
            return JsonSerializer.Serialize(new { version = 1, colors = fields }, new JsonSerializerOptions { WriteIndented = true });
        }

        internal static ThemePalette? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 16384) return null;
            try
            {
                using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
                    version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int n) || n != 1 ||
                    !root.TryGetProperty("colors", out var colors) || colors.ValueKind != JsonValueKind.Object) return null;

                var seen = new HashSet<ThemeRole>();
                var palette = Original;
                foreach (var entry in colors.EnumerateObject())
                {
                    if (!Enum.TryParse<ThemeRole>(entry.Name, ignoreCase: true, out var role) ||
                        entry.Name != role.ToString().ToLowerInvariant() || !seen.Add(role) ||
                        entry.Value.ValueKind != JsonValueKind.String || !TryColor(entry.Value.GetString(), out uint rgb)) return null;
                    palette = palette.With(role, rgb);
                }
                return seen.Count == Enum.GetValues<ThemeRole>().Length && palette.IsReadable ? palette : null;
            }
            catch (JsonException) { return null; }
        }
    }
}
