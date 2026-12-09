using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Scarlett.Theming
{
    internal static class StudioBundle
    {
        internal const int ImageLimit = 8 * 1024 * 1024;
        internal const int ArchiveLimit = ImageLimit + StudioProfile.FileLimit + 64 * 1024;

        internal static string AssetId(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        internal static (StudioProfile Profile, byte[] Wallpaper)? Read(byte[] bytes)
        {
            if (bytes.Length > ArchiveLimit) return null;
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                if (archive.Entries.Count != 2) return null;
                var manifest = ReadEntry(archive, "appearance.json", StudioProfile.FileLimit);
                var image = ReadEntry(archive, "wallpaper.image", ImageLimit);
                if (manifest == null || image == null) return null;
                var profile = StudioJson.Import(Encoding.UTF8.GetString(manifest), allowWallpaper: true);
                return profile?.Wallpaper == AssetId(image) ? (profile, image) : null;
            }
            catch (IOException) { return null; }
            catch (InvalidDataException) { return null; }
        }

        internal static byte[] Write(StudioProfile profile, byte[] wallpaper)
        {
            if (wallpaper.Length > ImageLimit || profile.Wallpaper != AssetId(wallpaper) || !profile.IsValid())
                throw new InvalidDataException("Wallpaper does not match the profile.");
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteEntry(archive, "appearance.json", Encoding.UTF8.GetBytes(StudioJson.Export(profile)));
                WriteEntry(archive, "wallpaper.image", wallpaper);
            }
            return stream.ToArray();
        }

        private static byte[]? ReadEntry(ZipArchive archive, string name, int maxBytes)
        {
            var matches = archive.Entries.Where(entry => entry.FullName == name).ToArray();
            if (matches.Length != 1 || matches[0].Length < 1 || matches[0].Length > maxBytes) return null;
            using var stream = matches[0].Open();
            var bytes = new byte[(int)matches[0].Length];
            stream.ReadExactly(bytes);
            return stream.ReadByte() == -1 ? bytes : null;
        }

        private static void WriteEntry(ZipArchive archive, string name, byte[] bytes)
        {
            using var stream = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
            stream.Write(bytes);
        }
    }
}
