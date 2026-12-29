using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Providers.TCP.Utils;

namespace Monica.DataChannel.Providers.TCP;

/// <summary>
/// Connects a data-channel pipeline to an outbound TCP client owned by the current host.
/// </summary>
/// <param name="metadata">The TCP client configuration.</param>
/// <param name="logger">The host logger for connection events.</param>
/// <param name="runtime">The current host's TCP connection runtime.</param>
public class TcpClientEndpoint(
    TcpClientOptions metadata,
    ILogger<TcpClientEndpoint> logger,
    TcpConnectionRuntime runtime) : CommunicationEndpointBase<TcpChunk, TcpWrite>, IChannelOutput
{
    bool? IChannelOutput.IsOutputAvailable => IsConnected;

    private TcpClientExtends? _client;

    /// <summary>Gets whether this endpoint currently has a connected peer. A later write can still fail.</summary>
    public bool IsConnected => _client?.Connected == true;

    internal Guid? CurrentEpoch => _client is { Connected: true } client ? client.ConnectionEpoch : null;

    /// <inheritdoc />
    protected override Task WriteAsync(TcpWrite message, ChannelWriteContext data)
    {
        if (metadata.Direction == ConnectionDirection.Input)
            throw new InvalidOperationException("The TCP endpoint is input-only.");
        return GetClient().SendMsg(message.Payload, logger, data.CancellationToken, data);
    }

    /// <inheritdoc />
    public override async Task InitAsync(CancellationToken cancellationToken = default)
    {
        await DisposeAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _client = new TcpClientExtends(runtime) { Pipe = Pipe, WriteTimeout = metadata.WriteTimeout };
        _client.MsgReceivedEvent = async (eventArgs, token) =>
        {
            if (metadata.Direction == ConnectionDirection.Output) return;
            if (eventArgs.Reader is { } reader)
                await reader.DeliverAsync(eventArgs.Data, DeliverFrameAsync, token);
            else
                await DeliverMessageAsync(new TcpChunk(eventArgs.Data, eventArgs.ConnectionName, eventArgs.ConnectionEpoch), token);
        };
        _client.Init(metadata, logger);
    }


    /// <inheritdoc />
    public override async Task DisposeAsync(CancellationToken cancellationToken = default)
    {
        if (_client is { } client) await client.DisposeAsync();
        _client = null;
    }

    private TcpClientExtends GetClient()
    {
        return _client ?? throw new InvalidOperationException("TCP client is not initialized.");
    }
}
