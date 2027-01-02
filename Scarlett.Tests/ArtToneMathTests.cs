using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ArtToneMathTests
    {
        [Fact]
        public void LiquidRefractionPreservesFlatColoursAndBendsGradientsWithoutChangingTheCache()
        {
            byte[] art=Solid(Width,Height,245,91,27);
            Assert.Equal(art,ArtToneMath.Refract(art,Width,Height));
            Assert.Empty(ArtToneMath.Refract(art,Width+1,Height));
            Assert.Equal(new byte[]{7,6,5,255},ArtToneMath.Refract(new byte[]{7,6,5,255},1,1));
            for(int i=0;i<Width*Height;i++) art[i*4]=(byte)(i%Width);
            var before=(byte[])art.Clone();
            var result=ArtToneMath.Refract(art,Width,Height);
            Assert.Equal(before,art);
            Assert.False(result.AsSpan().SequenceEqual(before));
            for(int i=0;i<Width*Height;i++) Assert.Equal(255,(int)result[4*i+3]);
        }

        private const int Width = 96, Height = 54;

        private static byte[] Solid(int width, int height, byte r, byte g, byte b, byte a = 255)
        {
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++)
                Set(pixels, i, r, g, b, a);
            return pixels;
        }

        private static void Set(byte[] pixels, int index, byte r, byte g, byte b, byte a = 255)
        {
            pixels[index * 4] = b;
            pixels[index * 4 + 1] = g;
            pixels[index * 4 + 2] = r;
            pixels[index * 4 + 3] = a;
        }

        private static double Luma(byte[] pixels, int index) =>
            (0.2126 * pixels[index * 4 + 2] + 0.7152 * pixels[index * 4 + 1] + 0.0722 * pixels[index * 4]) / 255.0;

        [Fact]
        public void VividRedArtGlowsRedAtHighStrength()
        {
            var (r, g, b, strength) = ArtToneMath.Glow(Solid(Width, Height, 220, 20, 30), Width, Height);

            Assert.True(r > 200, $"R was {r}");
            Assert.True(r > g * 2 && r > b * 2, $"glow was {r},{g},{b}");
            Assert.True(strength > 0.9, $"strength was {strength}");
        }

        [Fact]
        public void GlowFollowsTheVividColourNotTheAverage()
        {
            var pixels = Solid(Width, Height, 40, 40, 40);
            for (int y = 0; y < 12; y++)
                for (int x = 0; x < 20; x++)
                    Set(pixels, y * Width + x, 30, 80, 230);

            var (r, g, b, strength) = ArtToneMath.Glow(pixels, Width, Height);

            Assert.True(b > r && b > g, $"glow was {r},{g},{b}");
            Assert.True(b > 180, $"B was {b}");
            Assert.True(strength > 0, $"strength was {strength}");
        }

        [Fact]
        public void GreyArtGetsTheNeutralGlowWithNoStrength()
        {
            var pixels = new byte[Width * Height * 4];
            for (int i = 0; i < Width * Height; i++)
            {
                byte level = (byte)(i * 7 % 256);
                Set(pixels, i, level, level, level);
            }

            Assert.Equal(((byte)0xB4, (byte)0xBC, (byte)0xC6, 0.0), ArtToneMath.Glow(pixels, Width, Height));
        }

        [Fact]
        public void EmptyArtDoesNotThrow()
        {
            Assert.Equal(0.0, ArtToneMath.Glow(ReadOnlySpan<byte>.Empty, 0, 0).Strength);
            Assert.Equal(0.0, ArtToneMath.Glow(ReadOnlySpan<byte>.Empty, Width, Height).Strength);
            Assert.Equal(0.0, ArtToneMath.Glow(Solid(Width, Height, 220, 20, 30, a: 0), Width, Height).Strength);
            Assert.Empty(ArtToneMath.Backdrop(ReadOnlySpan<byte>.Empty, 0, 0));
        }

        [Fact]
        public void BackdropCapsBrightnessAndIsOpaque()
        {
            var backdrop = ArtToneMath.Backdrop(Solid(Width, Height, 255, 255, 255), Width, Height);

            Assert.Equal(Width * Height * 4, backdrop.Length);
            for (int i = 0; i < Width * Height; i++)
            {
                Assert.True(Luma(backdrop, i) <= 0.43, $"pixel {i} luma was {Luma(backdrop, i)}");
                Assert.Equal(255, backdrop[i * 4 + 3]);
            }
        }

        [Fact]
        public void BackdropBlursHardEdges()
        {
            // Grey rather than white on the right so the brightness cap doesn't flatten the edge.
            var pixels = Solid(Width, Height, 0, 0, 0);
            for (int y = 0; y < Height; y++)
                for (int x = Width / 2; x < Width; x++)
                    Set(pixels, y * Width + x, 100, 100, 100);

            var backdrop = ArtToneMath.Backdrop(pixels, Width, Height);

            Assert.Equal(pixels.Length, backdrop.Length);
            int row = Height / 2 * Width;
            double left = Luma(backdrop, row), edge = Luma(backdrop, row + Width / 2), right = Luma(backdrop, row + Width - 1);
            Assert.True(left < edge && edge < right, $"left {left}, edge {edge}, right {right}");
        }

        [Fact]
        public void BackdropBoostsSaturationAndKeepsTheHue()
        {
            var backdrop = ArtToneMath.Backdrop(Solid(Width, Height, 150, 100, 80), Width, Height);

            int middle = Height / 2 * Width + Width / 2;
            byte b = backdrop[middle * 4], g = backdrop[middle * 4 + 1], r = backdrop[middle * 4 + 2];
            Assert.True(r > g && g > b, $"backdrop was {r},{g},{b}");
            double before = (150 - 80) / 150.0, after = (r - b) / (double)r;
            Assert.True(after > before, $"saturation went from {before} to {after}");
        }
    }
}
