using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    internal static class UpdatePayload
    {
        internal static async Task DownloadAsync(HttpClient client, ForkRelease release, Stream file, CancellationToken token,
            IProgress<int>? progress = null)
        {
            using var response = await client.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var download = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[81920];
            long total = 0;
            int count, lastPercent = -1;
            while ((count = await download.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += count;
                if (total > release.Size) throw new InvalidDataException("Scarlett Setup is larger than expected.");
                await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                int percent = (int)(100L * total / release.Size);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress?.Report(percent);
                }
            }
        }

        internal static async Task VerifyAsync(ForkRelease release, Stream file, CancellationToken token)
        {
            if (file.Length != release.Size || !(await SHA256.HashDataAsync(file, token)).AsSpan().SequenceEqual(release.Sha256))
                throw new InvalidDataException("The Scarlett Setup download could not be verified.");
        }
    }
}
