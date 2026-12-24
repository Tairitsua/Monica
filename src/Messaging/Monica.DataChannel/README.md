# Monica.DataChannel

[![NuGet](https://img.shields.io/nuget/v/Monica.DataChannel.svg)](https://www.nuget.org/packages/Monica.DataChannel/)
[![License](https://img.shields.io/github/license/Tairitsua/Monica.svg)](../LICENSE.txt)

> Maturity: **Labs**. DataChannel is intentionally outside Monica's Stable 1.0 contract and may change as its provider and lifecycle model is refined.

`Monica.DataChannel` composes bidirectional data pipelines from an inner endpoint, an outer endpoint, and optional transform or monitoring middleware. Pipeline declarations and runtime state belong to the current Monica host; two hosts in one process do not share registrations, TCP connections, or channel diagnostics.

## Install

The Kafka example below uses the Kafka transport package, which includes the core channel API.

```bash
dotnet add package Monica.DataChannel.Kafka --prerelease
```

## Minimal setup

Implement `IDataChannelSetup` and add each pipeline through the host-provided registrar. Every pipeline requires an outer endpoint; the inner endpoint defaults to `DefaultChannelEndpoint` when omitted.

```csharp
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Middlewares;
using Monica.DataChannel.Providers.Kafka;

public sealed class OrderingChannelSetup : IDataChannelSetup
{
    public void Setup(IDataChannelRegistrar channels)
    {
        channels.Add(
            id: "ordering.events",
            configure: pipeline => pipeline
                .SetOuterEndpoint(new KafkaOptions(ConnectionDirection.Output)
                {
                    BootstrapServers = "localhost:9092",
                    Topic = "ordering-events"
                })
                .AddPipeMiddleware<MessageCounterMiddleware>(),
            groupId: "ordering");
    }
}
```

Register the required setup inside the host-bound Monica callback:

```csharp
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

var builder = Host.CreateApplicationBuilder(args);

builder.AddMonica(monica =>
{
    monica.AddExceptionMonitor(options => options.MaxRetainedPerInstance = 20);
    monica.AddDataChannel(options =>
        {
            options.InitThreadCount = 4;
        })
        .UseSetup<OrderingChannelSetup>();
});

using var host = builder.Build();
await host.RunAsync();
```

`UseSetup<TSetup>()` is required. Monica invokes the automatic setup once per host and initializes its channels through `DataChannelInitializerService` during host startup.

## Send data

Inject `IDataChannelManager` at runtime. The manager can access only channels materialized for its host.

```csharp
using Monica.DataChannel.Abstractions;

public sealed class OrderEventPublisher(IDataChannelManager channels)
{
    public async Task PublishAsync(object message)
    {
        var channel = channels.Fetch("ordering.events")
            ?? throw new InvalidOperationException("The ordering event channel is not registered.");

        await channel.SendDataFromInnerAsync(message);
    }
}
```

## Public composition model

| Surface | Purpose |
|---|---|
| `IDataChannelSetup` | Declares all pipelines required by one host. |
| `IDataChannelRegistrar.Add(...)` | Registers a unique pipeline ID, optional group, endpoints, and middleware during startup. |
| `ChannelPipelineBuilder` | Configures inner/outer endpoints and direct or DI-resolved middleware. |
| `IDataChannelManager` | Fetches one channel, a group, or the current host's full channel snapshot at runtime. |
| `DataChannel` | Sends data from either side and exposes the materialized pipeline. |
| `DataChannelFacade` | Provides in-process operations for the workbench and read-only management queries for HTTP clients. |

Registration closes after the setup returns. Duplicate IDs, late registrations, and pipelines without an outer endpoint fail with an explicit exception.

## Providers

| Endpoint | Package |
| --- | --- |
| Default in-process endpoint | `Monica.DataChannel` |
| Kafka | `Monica.DataChannel.Kafka` |
| ActiveMQ OpenWire | `Monica.DataChannel.ActiveMQ` |
| TCP client or listener, UDP | `Monica.DataChannel` |
| Serial port | `Monica.DataChannel.Serial` |

TCP setups call `AddDataChannel().UseNetworkTransport()` to register the host connection registry.

Provider options derive from `CommunicationOptions` and declare a `ConnectionDirection`. External brokers, addresses, credentials, and durability remain deployment responsibilities.

Legacy Dapr binding source is preserved in the [Dapr archive](https://github.com/Tairitsua/Tairitsua.Monica.Dapr).

## Middleware

Use `AddPipeMiddleware<TMiddleware>()` for middleware resolved from the host's dependency injection container. Use `AddPipeMiddleware(instance)` only when the setup intentionally owns that instance.

Built-in middleware includes transform helpers, special-character filtering, logging/debugging helpers, and `MessageCounterMiddleware`. Information-display middleware exposes a host-local snapshot to the DataChannel operational UI.

## Operational endpoints and UI

Chain `UseManagementApi()` on `monica.AddDataChannel()` to expose setup status, channel status, exception details and exception summaries. Grant `DataChannel.View` to monitoring clients. Complete the web host with `app.UseMonica()` and `app.MapMonica()`. Lifecycle commands and history updates stay in process.

Install `Monica.DataChannel.UI` and call `monica.AddDataChannelUI()` to register the workbench.

## Lifecycle and boundaries

- Channel declarations, materialized pipelines, TCP state, and diagnostics are host-owned.
- Channels initialize with bounded concurrency (`InitThreadCount`, default `10`).
- Optional exception monitoring keeps the latest 10 qualifying exception logs per registration by default. Clearing retention preserves counts and channel state.
- Pipeline endpoints are disposed during graceful host shutdown.
- In-process and provider-local state is not a substitute for durable delivery or distributed coordination.

See [DataChannel.Framework.md](DataChannel.Framework.md) for the component and lifecycle model. The published Chinese module pack lives in `../Monica.Docs/docs/zh-CN/modules/data-channel/`.
