using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Scarlett.Theming
{
    internal static class StudioAssets
    {
        private const long StorageLimit = 96L * 1024 * 1024;
        private static string AssetDirectory => Path.Combine(ApplicationData.Current.LocalFolder.Path, "studio-assets");
        private static string PathFor(string id) => Path.Combine(AssetDirectory, id + ".image");

        internal static async Task<byte[]?> ReadSelectedAsync(StorageFile file, int limit)
        {
            using var stream = await file.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > (ulong)limit) return null;
            int size = (int)stream.Size;
            using var reader = new DataReader(stream);
            if (await reader.LoadAsync((uint)size) != (uint)size) return null;
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            return bytes;
        }

        internal static byte[]? ReadManaged(string id)
        {
            if (!StudioProfile.ValidAssetId(id)) return null;
            using var stream = File.OpenRead(PathFor(id));
            if (stream.Length is <= 0 or > StudioBundle.ImageLimit) return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            return StudioBundle.AssetId(bytes) == id ? bytes : null;
        }

        internal static async Task<string?> StoreWallpaperAsync(byte[] bytes)
        {
            if (bytes.Length is <= 0 or > StudioBundle.ImageLimit) return null;
            using var source = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(source);
            var codec = decoder.DecoderInformation.CodecId;
            if ((codec != BitmapDecoder.PngDecoderId && codec != BitmapDecoder.JpegDecoderId) ||
                decoder.PixelWidth == 0 || decoder.PixelHeight == 0 ||
                (ulong)decoder.PixelWidth * decoder.PixelHeight > 16_000_000) return null;
            source.Seek(0);
            var image = new BitmapImage { DecodePixelWidth = 1920 };
            await image.SetSourceAsync(source);

            var id = StudioBundle.AssetId(bytes);
            string path = PathFor(id);
            Directory.CreateDirectory(AssetDirectory);
            if (File.Exists(path)) return ReadManaged(id) != null ? id : null;
            if (new DirectoryInfo(AssetDirectory).EnumerateFiles().Sum(file => file.Length) + bytes.LongLength > StorageLimit)
                return null;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".pending";
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes);
                File.Move(temporary, path, overwrite: true);
                return id;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal static async Task<BitmapImage?> LoadWallpaperAsync(string id)
        {
            var bytes = await Task.Run(() => ReadManaged(id));
            if (bytes == null) return null;
            using var stream = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
            var image = new BitmapImage { DecodePixelWidth = 1920 };
            await image.SetSourceAsync(stream);
            return image;
        }
    }
}
