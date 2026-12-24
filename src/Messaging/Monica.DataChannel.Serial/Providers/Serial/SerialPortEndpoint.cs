using System.IO.Ports;
using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Providers.Serial;

/// <summary>Owns a serial port, preserves raw bytes, and awaits inbound pipeline work before reading another chunk.</summary>
public class SerialPortEndpoint(SerialPortOptions metadata, ILogger<SerialPortEndpoint> logger)
    : CommunicationEndpointBase<SerialPortOptions>(metadata), IChannelOutput
{
    bool? IChannelOutput.IsOutputAvailable => _releaseFailure is null && _port?.IsOpen == true;

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private SerialPort? _port;
    private CancellationTokenSource? _source;
    private Task? _receiveTask;
    private Exception? _releaseFailure;

    /// <inheritdoc />
    public override async Task InitAsync(CancellationToken cancellationToken = default)
    {
        await DisposeAsync(cancellationToken);
        Metadata.EnrichOrValidate();
        cancellationToken.ThrowIfCancellationRequested();
        var port = new SerialPort(Metadata.PortName, Metadata.BaudRate, Metadata.Parity, Metadata.DataBits, Metadata.StopBits)
        {
            Handshake = Metadata.Handshake,
            DtrEnable = Metadata.DtrEnable,
            RtsEnable = Metadata.RtsEnable
        };
        _port = port;
        try { port.Open(); }
        catch (Exception failure)
        {
            try { await DisposeAsync(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
        _source = new CancellationTokenSource();
        if (Metadata.Direction is ConnectionDirection.Input or ConnectionDirection.InputAndOutput)
            _receiveTask = ReceiveAsync(port.BaseStream, _source.Token);
    }

    /// <inheritdoc />
    public override async Task ReceiveDataAsync(ChannelDataContext data)
    {
        if (Metadata.Direction == ConnectionDirection.Input)
            throw new InvalidOperationException("The serial endpoint is input-only.");
        var bytes = TransportPayload.GetBytes(data.Data);
        await _writeLock.WaitAsync(data.CancellationToken);
        try
        {
            var port = _port;
            if (port?.IsOpen != true)
                throw new IOException("The serial port is not open.");
            var stream = port.BaseStream;
            data.BeginWrite();
            await stream.WriteAsync(bytes, data.CancellationToken);
            await stream.FlushAsync(data.CancellationToken);
            data.CompleteWrite();
        }
        finally { _writeLock.Release(); }
    }

    private async Task ReceiveAsync(Stream stream, CancellationToken cancellationToken)
    {
        await using var reader = Pipe.UsesTypedMessages ? Metadata.Framing?.CreateReader(Pipe) : null;
        var buffer = new byte[4096];
        while (!cancellationToken.IsCancellationRequested)
        {
            int count;
            try
            {
                count = await stream.ReadAsync(buffer, cancellationToken);
                if (count == 0) throw new IOException("The serial input stream closed.");
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                Pipe.IsNotAvailable = true;
                logger.LogError(exception, "Serial port receive failed on {ChannelId} {ChannelInstanceId}.", Pipe.Id, Pipe.InstanceId);
                break;
            }
            try
            {
                if (reader is not null)
                {
                    await reader.DeliverAsync(buffer.AsMemory(0, count), DeliverMessageAsync, cancellationToken);
                    continue;
                }
                var data = CreateData(Pipe.UsesTypedMessages ? (object)new ReadOnlyMemory<byte>(buffer, 0, count) : buffer[..count]);
                data.CancellationToken = cancellationToken;
                await SendDataAsync(data);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // The decoder or pipeline logged the failed attempt. Keep reading the port.
            }
        }
    }

    /// <inheritdoc />
    public override async Task DisposeAsync(CancellationToken cancellationToken = default)
    {
        if (_releaseFailure is not null) throw _releaseFailure;
        using var source = _source;
        _source = null;
        Exception? cancellationFailure = null;
        try { source?.Cancel(); }
        catch (Exception error) { cancellationFailure = error; }
        try
        {
            _port?.Dispose();
            _port = null;
            if (_receiveTask is not null) await _receiveTask;
        }
        catch (Exception error)
        {
            _releaseFailure = new InvalidOperationException(
                "Serial resource release could not be confirmed. Restart the host before reopening the channel.",
                cancellationFailure is null ? error : new AggregateException(cancellationFailure, error));
            throw _releaseFailure;
        }
        _receiveTask = null;
        if (cancellationFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cancellationFailure);
    }

    /// <inheritdoc />
    public override ConnectionDirection SupportedConnectionDirection() => ConnectionDirection.InputAndOutput;
}
