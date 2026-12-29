using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Providers.TCP.Utils;

namespace Monica.DataChannel.Providers.TCP;

/// <summary>Connects a pipeline to a host-owned TCP listener. Sends target only connections accepted by this listener.</summary>
/// <param name="metadata">The TCP listener configuration.</param>
/// <param name="logger">The host logger for connection events.</param>
/// <param name="runtime">The current host's TCP connection runtime.</param>
public class TcpServerEndpoint(TcpServerOptions metadata, ILogger<TcpServerEndpoint> logger, TcpConnectionRuntime runtime)
    : CommunicationEndpointBase<TcpChunk, TcpWrite>, IChannelOutput
{
    bool? IChannelOutput.IsOutputAvailable => runtime.GetServerClients(metadata.ServerAddress.Key).Any(client => client.Connected);

    internal TcpBroadcastFailure? LastBroadcastFailure => Volatile.Read(ref _lastBroadcastFailure);
    private TcpBroadcastFailure? _lastBroadcastFailure;

    private TcpServerExtends? _server;

    /// <summary>Gets the bound listener address after initialization, including an allocated ephemeral port.</summary>
    public System.Net.IPEndPoint? LocalEndpoint => _server?.Server?.LocalEndpoint as System.Net.IPEndPoint;

    /// <inheritdoc />
    protected override async Task WriteAsync(TcpWrite message, ChannelWriteContext data)
    {
        if (metadata.Direction == ConnectionDirection.Input)
            throw new InvalidOperationException("The TCP endpoint is input-only.");
        var key = message.ConnectionName;
        var bytes = message.Payload;
        var clients = runtime.GetServerClients(metadata.ServerAddress.Key)
            .Where(client => client.Connected && (key is null || client.ConnectionName == key)).ToArray();
        if (clients.Length == 0)
            throw new IOException("The TCP listener has no matching connected client.");
        for (var index = 0; index < clients.Length; index++)
        {
            try
            {
                await clients[index].SendMsg(bytes, logger, data.CancellationToken, data, index == clients.Length - 1);
            }
            catch when (clients.Length > 1)
            {
                Volatile.Write(ref _lastBroadcastFailure, new TcpBroadcastFailure(DateTimeOffset.UtcNow,
                    clients.Take(index).Select(client => client.ConnectionEpoch).ToArray(),
                    clients[index].ConnectionEpoch, clients.Length - index - 1));
                throw;
            }
        }
    }

    /// <inheritdoc />
    public override async Task InitAsync(CancellationToken cancellationToken = default)
    {
        await DisposeAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref _lastBroadcastFailure, null);
        _server = new TcpServerExtends(runtime) { Pipe = Pipe };
        _server.ReceivedMsgEvent = async (eventArgs, token) =>
        {
            if (metadata.Direction == ConnectionDirection.Output) return;
            if (eventArgs.Reader is { } reader)
                await reader.DeliverAsync(eventArgs.Data, DeliverFrameAsync, token);
            else
                await DeliverMessageAsync(new TcpChunk(eventArgs.Data, eventArgs.ConnectionName, eventArgs.ConnectionEpoch), token);
        };
        _server.Init(metadata, logger);
    }


    /// <inheritdoc />
    public override async Task DisposeAsync(CancellationToken cancellationToken = default)
    {
        if (_server is { } server) await server.DisposeAsync();
        _server = null;
    }
}
