using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;

namespace Scarlett.Services
{
    /// <summary>Colours sampled from one piece of art.</summary>
    internal sealed record ArtTone(Windows.UI.Color Glow, double Strength, byte[] Backdrop, int Width, int Height);

    internal static class ArtTones
    {
        // Art is decoded straight to this width; plenty for a glow colour and a heavily blurred wash.
        private const uint SampleWidth = 96;
        private const uint MinSampleHeight = 16, MaxSampleHeight = 128;

        // Past this many entries the cache starts over rather than tracking what is least used.
        private const int MaxCached = 400;

        private static readonly ConcurrentDictionary<string, Lazy<Task<ArtTone?>>> Tones = new(StringComparer.OrdinalIgnoreCase);

        // A page full of cards would otherwise decode every piece of art at once.
        private static readonly SemaphoreSlim Gate = new(2);

        /// <summary>Sampled once per file, off the UI thread. Null when there is no file or it cannot be decoded. Never throws.</summary>
        internal static Task<ArtTone?> GetAsync(string? path)
        {
            if (string.IsNullOrEmpty(path))
                return Task.FromResult<ArtTone?>(null);
            if (Tones.TryGetValue(path, out var known))
                return known.Value;
            // A file that isn't there yet may still be downloading, so don't remember the miss.
            if (!File.Exists(path))
                return Task.FromResult<ArtTone?>(null);

            if (Tones.Count >= MaxCached)
                Tones.Clear();
            return Tones.GetOrAdd(path, key => new Lazy<Task<ArtTone?>>(() => Task.Run(() => SampleAsync(key)))).Value;
        }

        /// <summary>The tone if it has already been sampled, without starting any work.</summary>
        internal static ArtTone? Cached(string? path)
        {
            if (string.IsNullOrEmpty(path) || !Tones.TryGetValue(path, out var lazy) || !lazy.IsValueCreated)
                return null;
            var task = lazy.Value;
            return task.IsCompletedSuccessfully ? task.Result : null;
        }

        private static async Task<ArtTone?> SampleAsync(string path)
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                using var file = File.OpenRead(path);
                using var stream = file.AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0)
                    return null;

                uint height = (uint)Math.Clamp(Math.Round(SampleWidth * (double)decoder.PixelHeight / decoder.PixelWidth),
                    MinSampleHeight, MaxSampleHeight);
                var transform = new BitmapTransform
                {
                    ScaledWidth = SampleWidth,
                    ScaledHeight = height,
                    InterpolationMode = BitmapInterpolationMode.Fant,
                };
                var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                    ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                byte[] pixels = data.DetachPixelData();

                int width = (int)SampleWidth, rows = (int)height;
                var (r, g, b, strength) = ArtToneMath.Glow(pixels, width, rows);
                byte[] backdrop = ArtToneMath.Backdrop(pixels, width, rows);
                return new ArtTone(Windows.UI.Color.FromArgb(255, r, g, b), strength, backdrop, width, rows);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] tone failed for {path}: {ex.Message}");
                return null;
            }
            finally
            {
                Gate.Release();
            }
        }
    }
}
