using System;
using System.Globalization;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scarlett.Theming
{
    internal sealed record StudioProfile(string Name, uint? Background, uint? Surface, uint? Accent, uint? Focus, int? LibraryColumns = null, int? MotionPercent = null,
        string? HomeTiles = null, string? ResumePlacement = null, int? RecentCount = null, int? RingWidth = null, int? RingRadius = null,
        string? Wallpaper = null, string? WallpaperScope = null, int? WallpaperStrength = null, bool WallpaperFit = false,
        string? HudPosition = null, string? HudSize = null, int? HudOpacity = null, int? SoundVolume = null)
    {
        internal static readonly StudioProfile Signature = new("Aurora", 0x0C1422, 0x172638, 0x73E1D1, 0xB5FBFF);
        internal static readonly StudioProfile Original = new("Original Scarlett", null, null, null, null);
        internal static IReadOnlyList<StudioProfile> Presets { get; } = Array.AsReadOnly(new[]
        {
            Original,
            Signature,
            new StudioProfile("OLED", 0x000000, 0x151515, 0xA5E8B4, 0xFFFFFF),
            new StudioProfile("Crimson", 0x160B11, 0x321520, 0xFFA5AE, 0xFFE0E5),
            new StudioProfile("Midnight", 0x100B22, 0x251A3F, 0xC9ADFF, 0xF2E4FF),
            new StudioProfile("High Contrast", 0x000000, 0x141414, 0xFFEB76, 0xFFFFFF),
            new StudioProfile("Retro Amber", 0x141008, 0x302412, 0xFFC371, 0xFFF0BF),
        });
        internal const int FileLimit = 32_768;
        internal const int ProfileLimit = 32;

        internal bool IsValid()
        {
            if ((Wallpaper != null && !ValidAssetId(Wallpaper)) || WallpaperScope is not (null or "home" or "library" or "both")
                || WallpaperStrength is not (null or 10 or 15 or 18)) return false;
            if (HudPosition is not (null or "top-left" or "top" or "top-right" or "bottom-left" or "bottom-right") ||
                HudSize is not (null or "S" or "M" or "L") || HudOpacity is not (null or 60 or 75 or 90) ||
                SoundVolume is not (null or 0 or 25 or 50 or 75 or 100)) return false;
            if (HomeTiles is not (null or "square" or "wide" or "square-fixed" or "portrait" or "portrait-fixed") ||
                ResumePlacement is not (null or "row" or "strip" or "dock") ||
                RecentCount is < 3 or > 30 || RingWidth is < 2 or > 6 || RingRadius is < 0 or > 24) return false;
            if (LibraryColumns is not (null or 4 or 6 or 8) || MotionPercent is not (null or 0 or 50 or 100 or 125)) return false;
            if (string.IsNullOrWhiteSpace(Name) || Name.Length > 40 || Name != Name.Trim()) return false;
            foreach (char c in Name) if (char.IsControl(c)) return false;
            foreach (uint? value in new[] { Background, Surface, Accent, Focus })
                if (value > 0xFFFFFF) return false;

            foreach (uint backdrop in new uint[] { Background ?? 0x0A0A0A, Surface ?? 0x1C1C1C, 0x3A3A3A })
            {
                if (Contrast(0x969696, backdrop) < 4.5 && backdrop != 0x3A3A3A) return false;
                if (Accent is uint accent && Contrast(accent, backdrop) < 4.5) return false;
                if (Focus is uint focus && Contrast(focus, backdrop) < 3) return false;
            }
            // When the background is tinted, the Home Play glyph also uses it against a light button.
            return Contrast(Background ?? 0x0A0A0A, 0xF2F2F2) >= 4.5;
        }

        internal static bool ValidAssetId(string id)
        {
            if (id.Length != 64) return false;
            foreach (char c in id)
                if (c is not (>= '0' and <= '9' or >= 'A' and <= 'F')) return false;
            return true;
        }

        internal static bool TryHex(string input, out uint value)
        {
            value = 0;
            return input.Length == 7 && input[0] == '#' &&
                uint.TryParse(input.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        internal static double Contrast(uint a, uint b)
        {
            static double Channel(uint c)
            {
                double v = (c & 255) / 255d;
                return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            static double Luma(uint rgb) => 0.2126 * Channel(rgb >> 16) + 0.7152 * Channel(rgb >> 8) + 0.0722 * Channel(rgb);
            double x = Luma(a), y = Luma(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }
    }

    internal sealed record StudioDocument(int Version, StudioProfile? Active, StudioProfile[] Profiles);

    internal static class StudioJson
    {
        private sealed record Exchange(int Version, StudioProfile Profile);
        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            MaxDepth = 8,
            WriteIndented = true,
        };

        internal static string Write(StudioDocument document) => JsonSerializer.Serialize(document, Options);
        internal static string Export(StudioProfile profile) => JsonSerializer.Serialize(new Exchange(1, profile), Options);

        internal static StudioProfile? Import(string text, bool allowWallpaper = false) =>
            Read<Exchange>(text) is { Version: 1, Profile: { } profile } &&
                (allowWallpaper || profile.Wallpaper == null) && profile.IsValid() ? profile : null;

        internal static StudioDocument? ReadDocument(string text)
        {
            var document = Read<StudioDocument>(text);
            if (document is not { Version: 1, Profiles: { Length: <= StudioProfile.ProfileLimit } } ||
                document.Active?.IsValid() == false) return null;

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var profile in document.Profiles)
                if (profile == null || !profile.IsValid() || !names.Add(profile.Name)) return null;

            return document;
        }

        private static T? Read<T>(string text) where T : class
        {
            if (text.Length > StudioProfile.FileLimit) return null;
            try { return JsonSerializer.Deserialize<T>(text, Options); }
            catch (JsonException) { return null; }
        }
    }
}
