using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Providers.TCP.Utils;

namespace Monica.DataChannel.Providers.TCP;

internal sealed partial class TcpClientExtends : IAsyncDisposable
{
    private readonly TcpConnectionRuntime _runtime;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    internal TcpClientExtends(TcpConnectionRuntime runtime) => _runtime = runtime;

    internal TimeSpan WriteTimeout { get; init; } = TimeSpan.FromSeconds(30);
    internal volatile bool Connected;
    internal DateTime? LastSendMsgTime { get; set; }
    internal TcpClient? Client { get; set; }
    internal Func<MsgReceivedEventArgs, CancellationToken, Task>? MsgReceivedEvent { get; set; }
    internal bool IsMainThread { get; set; }
    internal bool IsServerConnection { get; set; }
    internal ChannelFraming? Framing { get; set; }
    internal string? ConnectionName { get; set; }
    internal Guid ConnectionEpoch { get; set; } = Guid.NewGuid();

    internal async Task SendMsg(ReadOnlyMemory<byte> bytes, ILogger logger, CancellationToken cancellationToken,
        ChannelDataContext? delivery = null, bool lastTarget = true)
    {
        var client = Client;
        var start = Stopwatch.GetTimestamp();
        if (!await _writeLock.WaitAsync(WriteTimeout, cancellationToken))
            throw new TimeoutException($"TCP send lock on '{ConnectionName}' was busy for {WriteTimeout}.");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Connected || client is null || !ReferenceEquals(Client, client))
                throw new IOException($"TCP connection '{ConnectionName}' is no longer available.");

            var stream = client.GetStream();
            var remaining = WriteTimeout - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero)
                throw new TimeoutException($"TCP write on '{ConnectionName}' expired before I/O.");

            Task? pending = null;
            delivery?.BeginWrite();
            try
            {
                var write = stream.WriteAsync(bytes, cancellationToken);
                if (write.IsCompleted) await write;
                else
                {
                    pending = write.AsTask();
                    await pending.WaitAsync(remaining, cancellationToken);
                }
            }
            catch
            {
                // A prefix may already be on the wire. Retire the socket and observe the real
                // write before releasing the caller's buffer or admitting the next frame.
                Connected = false;
                client.Dispose();
                if (IsServerConnection) _runtime.HandleServerDisconnect(this);
                if (pending is not null) await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                throw;
            }

            if (lastTarget) delivery?.CompleteWrite();
            LastSendMsgTime = DateTime.UtcNow;
            if (logger.IsEnabled(LogLevel.Debug))
                logger.LogDebug("Sent {Length} byte(s) to TCP connection {ConnectionName}.", bytes.Length, ConnectionName);
        }
        finally { _writeLock.Release(); }
    }
}
