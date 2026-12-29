using Microsoft.Extensions.Logging;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions;

namespace Examples.Monica.DataChannel;

/// <summary>Delivers shipment observations inside the host with a strongly typed transform and receiver.</summary>
public sealed class ShipmentChannel : IDataChannelSetup
{
    public const string Id = "shipments";

    public void Setup(IDataChannelRegistrar channels) => channels.Add(new ChannelOptions
    {
        Id = Id,
        Local = new WriterEndpoint<Shipment>(),
        Peer = new ApplicationEndpoint<ShipmentReceiver>(),
        Flow = ChannelFlow.LocalToPeer,
        ToPeerMiddleware = [Middleware.Use<DescribeShipment>()]
    });
}

public sealed record Shipment(Guid OrderId, string Outcome);

public sealed class DescribeShipment : IChannelMiddleware<Shipment, string>
{
    public ValueTask<string> InvokeAsync(Shipment message, ChannelContext context, CancellationToken cancellationToken) =>
        new($"Shipment {message.OrderId} · {message.Outcome}");
}

public sealed class ShipmentReceiver(ILogger<ShipmentReceiver> logger) : IChannelReceiver<string>
{
    public ValueTask ReceiveAsync(string message, ChannelContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("{ChannelId} delivered {Shipment}", context.ChannelId, message);
        return ValueTask.CompletedTask;
    }
}
