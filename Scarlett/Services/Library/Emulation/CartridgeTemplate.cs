using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>A rectangle in a template's pixels.</summary>
    internal readonly record struct TemplateRect(double X, double Y, double Width, double Height)
    {
        public double Aspect => Width / Height;
    }

    /// <summary>
    /// A drawing an emulated game's art goes into: a cartridge, card or case. The drawing itself is
    /// Assets\Cartridges\{Id}.png, see-through where the art shows and around its outline.
    /// </summary>
    /// <param name="Width">Size of the PNG. The outline sits inside it with room around for its shadow and the focus ring.</param>
    /// <param name="Art">Where the game's art goes, under the drawing.</param>
    /// <param name="ArtRadius">Corner radius to trim the art by, where its corners would otherwise show outside the outline.</param>
    /// <param name="Outline">The bounds of the object itself, without shadow.</param>
    /// <param name="LabelColor">Label colour for a game without art, 0xRRGGBB; its name is printed in <paramref name="LabelText"/>.</param>
    /// <param name="Ring">Path of the focus ring: the outline, a little outside it (in the PNG's pixels).</param>
    internal sealed record CartridgeTemplate(
        string Id, int Width, int Height, TemplateRect Art, double ArtRadius, TemplateRect Outline, int LabelColor, int LabelText, string Ring)
    {
        /// <summary>
        /// The outline's size when it's fitted into a box, keeping its shape. The whole drawing (with its shadow and
        /// ring space) is bigger by <see cref="Overhang"/> on every side.
        /// </summary>
        public (double Width, double Height) Fit(double maxWidth, double maxHeight)
        {
            double scale = Math.Min(maxWidth / Outline.Width, maxHeight / Outline.Height);
            return (Outline.Width * scale, Outline.Height * scale);
        }

        /// <summary>How far the drawing reaches past the outline on each side, when the outline is <paramref name="outlineWidth"/> wide.</summary>
        public double Overhang(double outlineWidth) => Outline.X * outlineWidth / Outline.Width;
    }

    internal static partial class CartridgeTemplates
    {
        // Built on first use: the table is in this class's other file, and fields across files have no set order.
        private static Dictionary<string, CartridgeTemplate>? _byId;
        private static Dictionary<string, CartridgeTemplate> ById => _byId ??= All.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

        /// <summary>The template with this id; an unknown id gives the plain cartridge.</summary>
        public static CartridgeTemplate Get(string? id) => id != null && ById.TryGetValue(id, out var t) ? t : ById["cart"];

        /// <summary>The template a platform's games are drawn in.</summary>
        public static CartridgeTemplate For(EmuPlatform platform) => Get(platform.Template);
    }
}
