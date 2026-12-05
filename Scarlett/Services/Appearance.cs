using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Windows.UI;

namespace Scarlett.Services
{
    /// <summary>Mutable shared brushes keep open WinUI views in sync without rebuilding or moving focus.</summary>
    internal static class Appearance
    {
        private static readonly Dictionary<(ThemeRole Role, uint Original, bool ButtonText), SolidColorBrush> Brushes = new();
        private static volatile ThemePalette? _palette;
        internal static ThemePalette? Palette => _palette;

        internal static void Apply(string id, string? custom)
        {
            ThemePalette? next = null;
            if (id == "custom") next = ThemePalette.Parse(custom);
            else if (id != "original")
                foreach (var item in ThemePalette.BuiltIns)
                    if (item.Id == id) { next = item.Palette; break; }

            if (next == _palette) return;
            _palette = next;
            foreach (var pair in Brushes)
                pair.Value.Color = Resolve(pair.Key.Role, pair.Key.Original, pair.Key.ButtonText);
            OverlayService.Changed();
        }

        internal static SolidColorBrush Brush(ThemeRole role, uint original) => Get(role, original, false);
        internal static SolidColorBrush ButtonText(uint original) => Get(ThemeRole.Button, original, true);

        private static SolidColorBrush Get(ThemeRole role, uint original, bool buttonText)
        {
            var key = (role, original, buttonText);
            if (!Brushes.TryGetValue(key, out var brush))
                Brushes.Add(key, brush = new SolidColorBrush(Resolve(role, original, buttonText)));
            return brush;
        }

        internal static SolidColorBrush FromColor(ThemeRole role, Color original) =>
            Brush(role, (uint)original.A << 24 | (uint)original.R << 16 | (uint)original.G << 8 | original.B);

        internal static Color Rgb(uint rgb, byte alpha = 255) =>
            Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        private static Color Resolve(ThemeRole role, uint original, bool buttonText)
        {
            if (_palette is not { } palette) return Rgb(original, (byte)(original >> 24));
            uint rgb = buttonText ? palette.ButtonText : role == ThemeRole.Accent ? palette.ReadableAccent : palette.Get(role);
            return Rgb(rgb);
        }

        internal static JsonObject? WidgetPalette()
        {
            if (_palette is not { } palette) return null;
            var result = new JsonObject();
            foreach (ThemeRole role in Enum.GetValues<ThemeRole>())
                result[role.ToString().ToLowerInvariant()] = (int)palette.Get(role);
            result["buttonText"] = (int)palette.ButtonText;
            return result;
        }

        internal static void AttachResources(ResourceDictionary resources, IEnumerable<(string Key, ThemeRole Role, uint Original)> entries)
        {
            foreach (var (key, role, original) in entries)
            {
                if (resources.TryGetValue(key, out var resource) && resource is SolidColorBrush brush)
                    Brushes[(role, original, false)] = brush;
                else
                    DebugLogger.Log($"[Appearance] XAML brush missing: {key}");
            }
        }
    }
}
