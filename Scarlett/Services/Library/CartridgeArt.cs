using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Draws an emulated game's tile: its platform's cartridge, card or case (a <see cref="CartridgeTemplate"/>) with the
    /// game's art showing through the label. The result is a transparent PNG, drawn once and cached, so a tile is just
    /// an image.
    /// </summary>
    internal static class CartridgeArt
    {
        /// <summary>Bump when the drawing changes, so cached tiles are drawn again.</summary>
        internal const int Version = 2;

        /// <summary>The art kinds to try for a template's label, best fit first: wide labels want wide art.</summary>
        internal static ArtKind[] ArtOrder(CartridgeTemplate template) => template.Art.Aspect switch
        {
            > 1.5 => new[] { ArtKind.Landscape, ArtKind.Cover },
            > 0.85 => new[] { ArtKind.Square, ArtKind.Cover },
            _ => new[] { ArtKind.Cover },
        };

        /// <summary>The template's drawing in the app's folder.</summary>
        internal static string DrawingPath(CartridgeTemplate template) =>
            Path.Combine(AppContext.BaseDirectory, "Assets", "Cartridges", template.Id + ".png");

        /// <summary>Draw the tile for a game and save it as a PNG.</summary>
        /// <param name="artFile">The game's art, or null to print its name on the label.</param>
        internal static void Render(CartridgeTemplate template, string title, string? artFile, string outputPng)
        {
            using var bitmap = new Bitmap(template.Width, template.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                // The art goes in first, a little past the label's edge; the drawing on top has a hole just where it shows.
                var label = new RectangleF((float)template.Art.X - 1, (float)template.Art.Y - 1, (float)template.Art.Width + 2, (float)template.Art.Height + 2);
                using var art = artFile == null ? null : LoadImage(artFile);
                var state = g.Save();
                using (var trim = Rounded(label, (float)template.ArtRadius)) g.SetClip(trim, CombineMode.Intersect);
                if (art != null)
                    g.DrawImage(art, label, Crop(art.Width, art.Height, label.Width / label.Height), GraphicsUnit.Pixel);
                else
                {
                    Color color = Rgb(template.LabelColor);
                    using var fill = new LinearGradientBrush(Rectangle.Ceiling(label), Mix(color, Color.White, 0.10f), Mix(color, Color.Black, 0.30f), LinearGradientMode.ForwardDiagonal);
                    g.FillRectangle(fill, label);
                    float inset = template.ArtRadius > 0 ? 0.2f : 0.09f;
                    Text(g, title, RectangleF.Inflate(label, -label.Width * inset, -label.Height * inset), Rgb(template.LabelText), Math.Min(label.Width, label.Height) * 0.2f, wrap: true);
                }
                g.Restore(state);

                using var drawing = LoadImage(DrawingPath(template)) ?? throw new FileNotFoundException("cartridge drawing missing", DrawingPath(template));
                g.DrawImage(drawing, new Rectangle(0, 0, template.Width, template.Height));
            }
            var tmp = outputPng + ".tmp";
            bitmap.Save(tmp, ImageFormat.Png);
            File.Move(tmp, outputPng, overwrite: true);
        }

        /// <summary>Load without keeping the file open (GDI+ locks a file for as long as its image lives).</summary>
        private static Image? LoadImage(string file)
        {
            try
            {
                using var stream = new MemoryStream(File.ReadAllBytes(file));
                using var source = Image.FromStream(stream);
                return new Bitmap(source);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or OutOfMemoryException or UnauthorizedAccessException)
            {
                // WebP and other formats GDI+ can't read: the label gets the name instead.
                DebugLogger.Log($"[Art] can't draw {Path.GetFileName(file)} on a cartridge: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The part of the art that fills a label of this shape. Art taller than the label keeps its upper part, where
        /// box art has its title.
        /// </summary>
        internal static RectangleF Crop(int width, int height, float aspect)
        {
            float w = width, h = height;
            if (w / h > aspect)
            {
                float cw = h * aspect;
                return new RectangleF((w - cw) / 2, 0, cw, h);
            }
            float ch = w / aspect;
            return new RectangleF(0, (h - ch) * 0.3f, w, ch);
        }

        /// <summary>Text centred in a box, shrunk until it fits. Wrapped text (a game's name) may take several lines.</summary>
        private static void Text(Graphics g, string text, RectangleF box, Color color, float size, bool wrap = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            };
            if (!wrap) format.FormatFlags |= StringFormatFlags.NoWrap;
            for (; ; size -= 2)
            {
                using var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
                var needed = wrap ? g.MeasureString(text, font, (int)box.Width, format) : g.MeasureString(text, font, int.MaxValue, format);
                if (size > 14 && (needed.Height > box.Height || needed.Width > box.Width)) continue;
                using var brush = new SolidBrush(color);
                g.DrawString(text, font, brush, box, format);
                break;
            }
        }

        private static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0) { path.AddRectangle(r); return path; }
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static Color Rgb(int rgb) => Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

        private static Color Mix(Color a, Color b, float t) =>
            Color.FromArgb(255, (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }
}
