using Scarlett.Services.Sleep;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The real pipe code, both ends in-process. The device deadlocked as soon as Scarlett and the daemon connected:
    /// both sent first on synchronous handles with no buffer, so neither ever read. These pin that down.
    /// </summary>
    public sealed class PowerButtonPipeTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

        private sealed class End : IDisposable
        {
            public readonly BlockingCollection<string> Lines = new();
            public PowerButtonPipe Pipe = null!;
            public string? Next() => Lines.TryTake(out var line, Wait) ? line : null;
            public void Dispose() => Pipe.Dispose();
        }

        private static string NewName() => $"Scarlett.Tests.{Guid.NewGuid():N}";

        private static async Task<(End Server, End Client)> ConnectAsync(TimeSpan? sendTimeout = null)
        {
            string name = NewName();
            var serverStream = PowerButtonPipe.CreateServer(name);
            var connecting = serverStream.WaitForConnectionAsync();
            var clientStream = PowerButtonPipe.Connect(name, Wait);
            Assert.NotNull(clientStream);
            await connecting.WaitAsync(Wait); // throws if the server never saw the client
            var server = new End();
            var client = new End();
            server.Pipe = new PowerButtonPipe(serverStream, server.Lines.Add, sendTimeout);
            client.Pipe = new PowerButtonPipe(clientStream!, client.Lines.Add, sendTimeout);
            return (server, client);
        }

        [Fact]
        public async Task BothSidesSendingTheMomentTheyConnectGetThrough()
        {
            var (server, client) = await ConnectAsync();
            using (server)
            using (client)
            {
                // What the daemon (ready) and Scarlett (hello) do on connect, at the same time, plus more behind it.
                var serverSends = Task.Run(() => Enumerable.Range(0, 50).All(i => server.Pipe.Post($"ready {i}")));
                var clientSends = Task.Run(() => Enumerable.Range(0, 50).All(i => client.Pipe.Post($"hello {i}")));
                Assert.True(await serverSends.WaitAsync(Wait));
                Assert.True(await clientSends.WaitAsync(Wait));
                for (int i = 0; i < 50; i++)
                {
                    Assert.Equal($"ready {i}", client.Next());
                    Assert.Equal($"hello {i}", server.Next());
                }
            }
        }

        [Fact]
        public async Task ASendGoesThroughWhileBothSidesAreBlockedReading()
        {
            var (server, client) = await ConnectAsync();
            using (server)
            using (client)
            {
                // Let both readers sit in a pending read (on a synchronous handle that held up every write).
                await Task.Delay(300);
                Assert.True(server.Pipe.Post("down"));
                Assert.Equal("down", client.Next());
                await Task.Delay(300);
                Assert.True(client.Pipe.Post("ack"));
                Assert.Equal("ack", server.Next());
                // And back and forth again, like ping/pong.
                for (int i = 0; i < 20; i++)
                {
                    Assert.True(client.Pipe.Post("ping"));
                    Assert.Equal("ping", server.Next());
                    Assert.True(server.Pipe.Post("pong"));
                    Assert.Equal("pong", client.Next());
                }
            }
        }

        [Fact]
        public async Task SendingToAPeerThatNeverReadsReturnsWithinItsBound()
        {
            var sendTimeout = TimeSpan.FromMilliseconds(500);
            string name = NewName();
            var serverStream = PowerButtonPipe.CreateServer(name);
            var connecting = serverStream.WaitForConnectionAsync();
            // A peer that connects and never reads anything.
            using var silent = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await silent.ConnectAsync((int)Wait.TotalMilliseconds);
            await connecting.WaitAsync(Wait);
            using var server = new PowerButtonPipe(serverStream, _ => { }, sendTimeout);

            // Far more than the pipe's buffers hold: the writes stall. Every Post must still return at once.
            string line = new('x', 2000);
            var posting = Stopwatch.StartNew();
            for (int i = 0; i < 40; i++)
            {
                var one = Stopwatch.StartNew();
                server.Post(line);
                Assert.True(one.ElapsedMilliseconds < 100, $"Post {i} blocked for {one.ElapsedMilliseconds} ms");
            }
            Assert.True(posting.ElapsedMilliseconds < 500, $"posting took {posting.ElapsedMilliseconds} ms");

            // The stalled write gives up within its bound and closes the channel.
            // WaitAsync throws if the channel stayed open with a stalled write.
            string why = await server.Closed.WaitAsync(sendTimeout + TimeSpan.FromSeconds(3));
            Assert.Contains("longer than", why);
            Assert.False(server.IsOpen);
            Assert.False(server.Post("ack"));
        }

        [Fact]
        public async Task AFullQueueClosesInsteadOfGrowing()
        {
            string name = NewName();
            var serverStream = PowerButtonPipe.CreateServer(name);
            var connecting = serverStream.WaitForConnectionAsync();
            using var silent = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await silent.ConnectAsync((int)Wait.TotalMilliseconds);
            await connecting.WaitAsync(Wait);
            using var server = new PowerButtonPipe(serverStream, _ => { }, TimeSpan.FromMinutes(1));

            string line = new('x', 2000);
            bool refused = false;
            for (int i = 0; i < 500 && !refused; i++) refused = !server.Post(line);
            Assert.True(refused);
            await server.Closed.WaitAsync(Wait);
        }

        [Fact]
        public async Task ThePeerLeavingClosesTheChannelAndPostsReturnFalse()
        {
            var (server, client) = await ConnectAsync();
            using (server)
            {
                client.Dispose();
                await server.Pipe.Closed.WaitAsync(Wait);
                Assert.False(server.Pipe.Post("down"));
            }
        }

        [Fact]
        public void NoServerMeansNoConnection()
        {
            var watch = Stopwatch.StartNew();
            Assert.Null(PowerButtonPipe.Connect(NewName(), TimeSpan.FromMilliseconds(200)));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3));
        }
    }
}
