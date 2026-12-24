using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Providers.UDP;

/// <summary>Owns a UDP socket and awaits each received datagram's pipeline delivery.</summary>
public class UdpEndpoint(UdpOptions metadata, ILogger<UdpEndpoint> logger) : CommunicationEndpointBase<UdpOptions>(metadata), IChannelOutput
{
    bool? IChannelOutput.IsOutputAvailable => _client is not null && _remoteEndpoint is not null;

    private UdpClient? _client;
    private IPEndPoint? _remoteEndpoint;
    private CancellationTokenSource? _source;
    private Task? _receiveTask;
    private Exception? _releaseFailure;

    /// <summary>Gets the bound socket address after initialization, including an allocated ephemeral port.</summary>
    public IPEndPoint? LocalEndpoint => _client?.Client.LocalEndPoint as IPEndPoint;

    /// <inheritdoc />
    public override async Task ReceiveDataAsync(ChannelDataContext data)
    {
        if (Metadata.Direction == ConnectionDirection.Input)
            throw new InvalidOperationException("The UDP endpoint is input-only.");
        var client = _client ?? throw new InvalidOperationException("The UDP endpoint is not initialized.");
        var remote = _remoteEndpoint ?? throw new InvalidOperationException("The UDP destination is not configured.");
        var bytes = TransportPayload.GetBytes(data.Data);
        data.BeginWrite();
        await client.SendAsync(bytes, remote, data.CancellationToken);
        data.CompleteWrite();
    }

    /// <inheritdoc />
    public override async Task InitAsync(CancellationToken cancellationToken = default)
    {
        await DisposeAsync(cancellationToken);
        Metadata.EnrichOrValidate();
        cancellationToken.ThrowIfCancellationRequested();
        var local = IPAddress.Parse(Metadata.Address);
        if (Metadata.RemoteAddress is { } remoteAddress && Metadata.RemotePort is { } remotePort)
        {
            var addresses = await Dns.GetHostAddressesAsync(remoteAddress, cancellationToken);
            var address = addresses.FirstOrDefault(address => address.AddressFamily == local.AddressFamily)
                ?? throw new InvalidOperationException("The UDP destination and bind address use different address families.");
            _remoteEndpoint = new IPEndPoint(address, remotePort);
        }
        _client = new UdpClient(new IPEndPoint(local, Metadata.Port));
        _source = new CancellationTokenSource();
        if (Metadata.Direction is ConnectionDirection.Input or ConnectionDirection.InputAndOutput)
            _receiveTask = ReceiveAsync(_client, _source.Token);
    }

    private async Task ReceiveAsync(UdpClient client, CancellationToken cancellationToken)
    {
        FrameReader? reader = null;
        IPEndPoint? sender = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var delivering = false;
                try
                {
                    var received = await client.ReceiveAsync(cancellationToken);
                    if (Pipe.UsesTypedMessages && Metadata.Framing is { } framing)
                    {
                        if (reader is null || !Metadata.ContinueFramesFromSameSender || !received.RemoteEndPoint.Equals(sender))
                        {
                            var previous = reader;
                            reader = null;
                            if (previous is not null) await previous.DisposeAsync();
                            reader = framing.CreateReader(Pipe);
                        }
                        sender = received.RemoteEndPoint;
                        delivering = true;
                        await reader!.DeliverAsync(received.Buffer, DeliverMessageAsync, cancellationToken);
                        continue;
                    }
                    var context = CreateData(Pipe.UsesTypedMessages ? new UdpDatagram(received.Buffer, received.RemoteEndPoint) : received.Buffer);
                    context.CancellationToken = cancellationToken;
                    if (!Pipe.UsesTypedMessages)
                    {
                        IDictionary<string, object?> metadata = context.Metadata;
                        metadata["RemoteEndpoint"] = received.RemoteEndPoint.ToString();
                    }
                    delivering = true;
                    await SendDataAsync(context);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
                catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested) { break; }
                catch (SocketException) when (cancellationToken.IsCancellationRequested) { break; }
                catch (Exception exception)
                {
                    if (!delivering)
                        logger.LogError(exception, "UDP receive failed on {ChannelId} {ChannelInstanceId}.", Pipe.Id, Pipe.InstanceId);
                    await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
                }
            }
        }
        finally { if (reader is not null) await reader.DisposeAsync(); }
    }

    /// <inheritdoc />
    public override async Task DisposeAsync(CancellationToken cancellationToken = default)
    {
        if (_releaseFailure is not null) throw _releaseFailure;
        using var source = _source;
        _source = null;
        _remoteEndpoint = null;
        Exception? cancellationFailure = null;
        try { source?.Cancel(); }
        catch (Exception error) { cancellationFailure = error; }
        try
        {
            _client?.Dispose();
            _client = null;
            if (_receiveTask is not null) await _receiveTask;
        }
        catch (OperationCanceledException error) when (_client is null && source?.IsCancellationRequested == true
            && error.CancellationToken == source.Token) { }
        catch (Exception error)
        {
            _releaseFailure = new InvalidOperationException(
                "UDP resource release could not be confirmed. Restart the host before reopening the channel.",
                cancellationFailure is null ? error : new AggregateException(cancellationFailure, error));
            throw _releaseFailure;
        }
        _receiveTask = null;
        if (cancellationFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cancellationFailure);
    }

    /// <inheritdoc />
    public override ConnectionDirection SupportedConnectionDirection() => ConnectionDirection.InputAndOutput;
}
