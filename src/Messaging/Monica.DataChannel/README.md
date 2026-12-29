# Monica.DataChannel

[![NuGet](https://img.shields.io/nuget/v/Monica.DataChannel.svg)](https://www.nuget.org/packages/Monica.DataChannel/)
[![License](https://img.shields.io/github/license/Tairitsua/Monica.svg)](../../../LICENSE.txt)

> `Monica.DataChannel` is part of Monica's **Stable** 1.0 contract. The optional `Monica.DataChannel.Kafka` and `Monica.DataChannel.UI` packages are **Labs**.

A channel has a host-local ID, two endpoints and a `ChannelFlow`. Use the same declaration for process-local delivery, TCP, UDP or Kafka. Registrations, connections and diagnostics belong to the current host.

## Send a message inside the host

Install `Monica.DataChannel`. Register the setup through Monica, then inject `IDataChannelManager` into the sender after host startup.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.Core.Modularity.Extensions;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions;
using Monica.Modules;

var builder = Host.CreateApplicationBuilder(args);
builder.AddMonica(monica => monica.AddDataChannel().UseSetup<ShipmentChannel>());
using var host = builder.Build();
await host.StartAsync();
try
{
    var manager = host.Services.GetRequiredService<IDataChannelManager>();
    var writer = manager.GetWriter<Shipment>("shipments");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await writer.WriteAsync(new Shipment(Guid.NewGuid(), "Ready"), timeout.Token);
}
finally
{
    await host.StopAsync();
}

public sealed record Shipment(Guid OrderId, string Outcome);

public sealed class ShipmentChannel : IDataChannelSetup
{
    public void Setup(IDataChannelRegistrar channels) => channels.Add(new ChannelOptions
    {
        Id = "shipments",
        Local = new WriterEndpoint<Shipment>(),
        Peer = new ApplicationEndpoint<ShipmentReceiver>(),
        Flow = ChannelFlow.LocalToPeer
    });
}

public sealed class ShipmentReceiver(ILogger<ShipmentReceiver> logger) : IChannelReceiver<Shipment>
{
    public ValueTask ReceiveAsync(Shipment message, ChannelContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Shipment {OrderId} checked", message.OrderId);
        return ValueTask.CompletedTask;
    }
}
```

The writer type must match the local declaration exactly. `WriteAsync` waits for the receiver and delivery scope to finish. A receiver may inject scoped services. For a typed transformation before receipt, see the [compiled example](../../../examples/Examples.Monica/DataChannel/ShipmentChannel.cs).

## Connect a transport

- Choose `PeerToLocal` for input. Supply an `ApplicationEndpoint<TReceiver>` and consume the peer's message type.
- Choose `LocalToPeer` for output. Supply a `WriterEndpoint<TWrite>` and pass the cancellation token to the writer.
- Choose `Duplex` for both. `ApplicationEndpoint<TReceiver, TWrite>` can receive and write different types.
- Set `ToLocalMiddleware` or `ToPeerMiddleware` to an ordered list of `Middleware.Use<TStep>()` registrations. Each `IChannelMiddleware<TIn, TOut>` produces the next step's input. The host checks both chains before opening connections.

TCP uses `TcpChunk` and `TcpWrite` and requires `AddDataChannel().UseNetworkTransport()`. UDP uses `UdpDatagram` and `ReadOnlyMemory<byte>`. The optional Kafka package uses `KafkaInboundMessage` and `KafkaOutboundMessage` with explicit bytes, keys and headers.

Stopping closes admission in both directions and waits for in-flight work and source acknowledgements. After `DrainTimeout` (30 seconds by default) Monica requests cancellation and still waits for cleanup. Implementations must observe the supplied token. Use `WriteWithOutcomeAsync` when retry decisions depend on whether the target accepted the write.

See the [DataChannel skill reference](../../../skills/monica-infra-messaging/references/data-channels.md) for transport configuration, delivery, recovery and management.
