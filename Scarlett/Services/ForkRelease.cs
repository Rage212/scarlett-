using System;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Services
{
    internal sealed record ForkRelease(Version Version, Uri InstallerUrl, byte[] Sha256, long Size, string Notes, bool Experimental)
    {
        internal const string Repository = "Rage212/scarlett-";

        internal static ForkRelease? Select(JsonElement releases, Version installed, string platform, bool experimental, bool repair)
        {
            if (releases.ValueKind != JsonValueKind.Array || platform is not ("x64" or "arm64")) return null;
            ForkRelease? best = null;
            foreach (var release in releases.EnumerateArray())
            {
                if (!release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
                    !release.TryGetProperty("tag_name", out var tagValue) || tagValue.GetString() is not { } tag ||
                    !release.TryGetProperty("prerelease", out var prerelease)) continue;

                bool preview = prerelease.ValueKind == JsonValueKind.True;
                if (preview && !experimental) continue;
                const string suffix = "-experimental";
                string number = preview && tag.EndsWith(suffix, StringComparison.Ordinal) ? tag[..^suffix.Length] : tag;
                if (!number.StartsWith('v') || !Version.TryParse(number.AsSpan(1), out var version) || version.Build < 0 ||
                    version.Revision >= 0 || tag != $"v{version}{(preview ? suffix : "")}" ||
                    (repair ? version != installed : version <= installed)) continue;

                string filename = $"ScarlettForkSetup-{version}-{platform}.exe";
                if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.GetProperty("name").GetString() != filename || asset.GetProperty("state").GetString() != "uploaded" ||
                        !asset.TryGetProperty("digest", out var hash) || hash.GetString() is not { Length: 71 } digest ||
                        !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest.Skip(7).All(Uri.IsHexDigit) ||
                        !asset.TryGetProperty("size", out var sizeValue) || !sizeValue.TryGetInt64(out long size) ||
                        size <= 0 || size > 1024L * 1024 * 1024) continue;
                    if (best != null && (version < best.Version || (version == best.Version && (preview || !best.Experimental)))) break;
                    var url = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{filename}");
                    string notes = release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
                    best = new ForkRelease(version, url, Convert.FromHexString(digest.AsSpan(7)), size,
                        notes[..Math.Min(notes.Length, 16384)], preview);
                    break;
                }
            }
            return best;
        }
    }
}
