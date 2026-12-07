using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The pipe between Scarlett and the power button daemon, and a line channel over it that can never block its
    /// callers. Both ends open the pipe for overlapped I/O (a synchronous pipe handle serializes reads and writes, so a
    /// pending read held up every write) with real buffers. Lines are sent by one writer task from a queue, each write
    /// bounded by a timeout: a peer that stops reading closes the channel instead of wedging anyone. Received lines are
    /// handed to a callback on the reader task. No WinUI here, so the tests can run the real thing.
    /// </summary>
    internal sealed class PowerButtonPipe : IDisposable
    {
        public const int BufferSize = 4096;
        public static readonly TimeSpan DefaultSendTimeout = TimeSpan.FromSeconds(2);
        private const int MaxQueued = 64;

        private readonly PipeStream _stream;
        private readonly Action<string> _onLine;
        private readonly TimeSpan _sendTimeout;
        private readonly ConcurrentQueue<string> _queue = new();
        private readonly SemaphoreSlim _queued = new(0);
        private readonly CancellationTokenSource _closing = new();
        private readonly TaskCompletionSource<string> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _queuedCount, _isClosed;

        /// <summary>The daemon's end, not yet connected.</summary>
        public static NamedPipeServerStream CreateServer(string name) =>
            new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, BufferSize, BufferSize);

        /// <summary>Scarlett's end, connected, or null when no daemon answered in time.</summary>
        public static NamedPipeClientStream? Connect(string name, TimeSpan timeout)
        {
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                pipe.Connect((int)timeout.TotalMilliseconds);
                return pipe;
            }
            catch (Exception)
            {
                pipe.Dispose();
                return null;
            }
        }

        /// <summary>Starts reading and writing right away. Takes ownership of the stream.</summary>
        public PowerButtonPipe(PipeStream stream, Action<string> onLine, TimeSpan? sendTimeout = null)
        {
            _stream = stream;
            _onLine = onLine;
            _sendTimeout = sendTimeout ?? DefaultSendTimeout;
            _ = Task.Run(ReadAsync);
            _ = Task.Run(WriteAsync);
        }

        public bool IsOpen => Volatile.Read(ref _isClosed) == 0;

        /// <summary>Completes with the reason once the channel is closed (the peer left, a write timed out, Dispose).</summary>
        public Task<string> Closed => _closed.Task;

        /// <summary>Queue a line. Never blocks. False when the channel is closed or the peer has fallen too far behind.</summary>
        public bool Post(string line)
        {
            if (!IsOpen) return false;
            if (Interlocked.Increment(ref _queuedCount) > MaxQueued)
            {
                Interlocked.Decrement(ref _queuedCount);
                Close("the other side stopped reading");
                return false;
            }
            _queue.Enqueue(line);
            _queued.Release();
            return true;
        }

        public void Dispose() => Close("closed");

        private void Close(string why)
        {
            if (Interlocked.Exchange(ref _isClosed, 1) == 1) return;
            try { _closing.Cancel(); } catch { }
            try { _stream.Dispose(); } catch { }
            _closed.TrySetResult(why);
        }

        private async Task WriteAsync()
        {
            try
            {
                while (true)
                {
                    await _queued.WaitAsync(_closing.Token).ConfigureAwait(false);
                    if (!_queue.TryDequeue(out var line)) continue;
                    Interlocked.Decrement(ref _queuedCount);
                    var bytes = Encoding.UTF8.GetBytes(line + "\n");
                    using var bounded = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                    bounded.CancelAfter(_sendTimeout);
                    try { await _stream.WriteAsync(bytes, bounded.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!_closing.IsCancellationRequested)
                    {
                        Close($"a send took longer than {_sendTimeout.TotalMilliseconds:0} ms");
                        return;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Close($"send failed: {ex.Message}"); }
        }

        private async Task ReadAsync()
        {
            string why = "the other side closed the pipe";
            try
            {
                using var reader = new StreamReader(_stream, new UTF8Encoding(false), false, BufferSize, leaveOpen: true);
                while (true)
                {
                    var line = await reader.ReadLineAsync(_closing.Token).ConfigureAwait(false);
                    if (line == null) break;
                    try { _onLine(line); }
                    catch (Exception ex) { PowerButtonLog.Log($"handling '{line}' failed: {ex.Message}"); }
                }
            }
            catch (OperationCanceledException) { why = "closed"; }
            catch (Exception ex) { why = $"receive failed: {ex.Message}"; }
            Close(why);
        }
    }
}
