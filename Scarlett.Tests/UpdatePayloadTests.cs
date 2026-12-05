using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests;

public sealed class UpdatePayloadTests
{
    [Fact]
    public async Task DownloadReportsProgressAndVerifiesTheGitHubDigest()
    {
        byte[] bytes = new byte[160_000];
        bytes[17] = 123;
        var release = Release(bytes);
        using var http = new HttpClient(new PayloadResponse(bytes));
        using var file = new MemoryStream();
        var progress = new RecordedProgress();
        await UpdatePayload.DownloadAsync(http, release, file, CancellationToken.None, progress);
        Assert.Equal(100, progress.Values[^1]);
        file.Position = 0;
        await UpdatePayload.VerifyAsync(release, file, CancellationToken.None);
    }

    [Theory]
    [InlineData(3)] // truncated
    [InlineData(4)] // same size, wrong hash
    [InlineData(5)] // larger than the advertised asset
    public async Task CorruptInstallerIsRejected(int received)
    {
        var release = Release(new byte[] { 1, 2, 3, 4 });
        using var http = new HttpClient(new PayloadResponse(new byte[received]));
        using var file = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await UpdatePayload.DownloadAsync(http, release, file, CancellationToken.None);
            file.Position = 0;
            await UpdatePayload.VerifyAsync(release, file, CancellationToken.None);
        });
    }

    private static ForkRelease Release(byte[] bytes) =>
        new(new Version(0, 2, 2), new Uri("https://github.com/Rage212/scarlett-/releases/download/v0.2.2-experimental/ScarlettForkSetup-0.2.2-x64.exe"),
            SHA256.HashData(bytes), bytes.Length, "", true);

    private sealed class RecordedProgress : IProgress<int>
    {
        internal List<int> Values { get; } = new();
        public void Report(int value) => Values.Add(value);
    }

    private sealed class PayloadResponse(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}
