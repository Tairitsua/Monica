# DataChannel

Use DataChannel (Labs) for a named bidirectional pipeline whose endpoints and middleware are owned by one running .NET host.

A Generic Host declares and starts automatic channels through hosted services. In a web host, call `app.UseMonica()` and `app.MapMonica()` for HTTP components and management endpoints. Install `Monica.DataChannel.Network` for UDP or TCP, `Monica.DataChannel.Serial` for serial ports, `Monica.DataChannel.ActiveMQ` for OpenWire, or `Monica.DataChannel.Kafka` for Kafka. TCP setups call `AddDataChannel().UseNetworkTransport()` to register the host-owned connection registry. Duplex OpenWire uses separate receiving and sending sessions on one connection. Install `Monica.DataChannel.UI` for the operator workbench.

## Register setups and send messages

Implement `IDataChannelSetup` and register one or more setups via `AddDataChannel().UseSetup<TSetup>()` (chaining multiple role-owned setups is supported; duplicate channel IDs or conflicting owners fail startup):

```csharp
public sealed class OrderChannelSetup : IDataChannelSetup
{
    public void Setup(IDataChannelRegistrar channels) => channels.Add(
        "orders", pipeline => pipeline.SetOuterEndpoint(new KafkaOptions(ConnectionDirection.Output)
        {
            BootstrapServers = "localhost:9092",
            Topic = "orders",
            SecurityProtocol = SecurityProtocol.Plaintext
        }));
}

builder.AddMonica(monica => monica.AddDataChannel().UseSetup<OrderChannelSetup>());

var channel = channels.Fetch("orders")
    ?? throw new InvalidOperationException("orders channel is not registered");
await channel.SendDataFromInnerAsync("order-42", cancellationToken);
```

- `SendDataFromInnerAsync` flows inner → outer; `SendDataFromOuterAsync` flows outer → inner. Transform middleware (`AddPipeMiddleware<T>()`) runs in registration order in both directions; the inner endpoint defaults to `DefaultChannelEndpoint`.
- **Lifecycle & Manual mode:** with `Application:AutonomousWork = false`, setups stay `Held` until explicitly started via `IDataChannelLifecycle` or `/datachannel-manage` (or Minimal APIs `GET /channel-setups` and `POST /channel-setups/{id}/start|stop|restart` when enabled). Components requiring startup-time HTTP middleware/routes cannot materialize manually and require Automatic startup (TCP, UDP, serial, and Kafka support manual start).
- **Role fault & quarantine:** startup faults isolate all channels owned by the failed role; runtime quarantine stops both directions, drains admitted work, and disposes endpoints. Report critical hook faults via `IRoleFaultCoordinator.ReportRuntimeResourceFault`.

## Native Kafka delivery

`KafkaOptions` defaults to SASL plaintext (`SCRAM-SHA-512`) and `AutoOffsetReset.Error` (fails visibly without a committed offset; set `Earliest` explicitly for new local groups).

- **Output:** accepts UTF-8 `string`, `byte[]`, `Memory<byte>`, `ReadOnlyMemory<byte>`, or null tombstone (`Acks.All`, idempotent producer, `ProducerDeliveryTimeout` 2 min, `ProducerShutdownTimeout` 10 s). Set partition keys via `IDataChannelPartitionKeyResolver` or metadata `KafkaMessageMetadata.OUTPUT_KEY_METADATA_KEY` (`Kafka.Key`); set raw headers via `KafkaMessageMetadata.OUTPUT_HEADERS_METADATA_KEY` (`Kafka.Headers`).
- **Input:** `EnableAutoCommit = false` is required. Processing is serial within each partition. Successful deliveries and terminal dispositions advance an explicit checkpoint. The owner commits across partitions after 64 completions (`CommitBatchSize`), after 250 ms (`CommitInterval`), or on idle polling. Completed business effects can replay until the broker confirms their checkpoint. `MaxUncommittedMessages` bounds active and unconfirmed work (default 256). Set `CommitBatchSize = 1` to require a confirmed commit before the next delivery in the same partition. Normal revocation attempts a final commit for the revoked partitions. Lost ownership discards their local checkpoints.
- **Input scheduling:** Up to `MaxConcurrentPartitions` partitions run concurrently (default 4). The consumer reads on demand and continues polling for assignment changes during slow processing. A busy partition can pause independently while others progress. Application buffering includes active work and is bounded by `MaxBufferedMessages` (64) and `MaxBufferedBytes` (64 MiB of keys, values and headers). One larger record can run alone. A record that does not fit is retried after its partition drains the admitted backlog and capacity is available. The native prefetch queue has its own budget. Set `ConsumerReceiveMessageMaxBytes` to accept a large framed response with smaller routine fetch targets. `InputPayloadFormat` defaults to strict UTF-8 text (`RawBytes` for binary).
- **Kafka diagnostics:** the endpoint sheet shows application-buffer bytes, active workers, partitions paused by backpressure, and completed records awaiting broker confirmation. A commit error belongs to an outstanding owned checkpoint and clears on confirmation or revocation. Broker lag is read separately from the Kafka console.
- **Processing retries & disposition:** after `ProcessingMaxAttempts` (default 3, `RetryDelay` 1 s), `ProcessingFailureAction` selects:

| Action | Behavior after exhaustion |
| --- | --- |
| `Block` (default) | Keeps partition offset uncommitted and marks the partition blocked until repair and reinitialization (other partitions continue). |
| `LogAndSkip` | Logs details, commits the next offset, and continues. |
| `DeadLetter` | Confirms publish to same-cluster `DeadLetterTopic` (with `monica-dlq-*` diagnostic headers), then commits source offset. |

- Rebalances and crashes can replay uncommitted records; keep business writes idempotent. Replace only the network boundary in tests through `IKafkaDataChannelClientFactory`.

## Raw transport pipelines (TCP, UDP, Serial)

TCP, UDP, and serial endpoints accept `byte[]`, `Memory<byte>`, `ReadOnlyMemory<byte>`, or UTF-8 `string` and provide **no** durable queue, framing, or receipt protocol:

| Options | Key configuration and behavior |
| --- | --- |
| `TcpClientOptions` | `IsClient = true`, unique `ClientAddress.Key`, `ConnectedExtend.Address` (`host:port`), `IsMainConnected` for primary input; reconnects every 2 s. Check `ConnectionEpoch` metadata to reset partial stream frames on reconnect. |
| `TcpServerOptions` | `IsServer = true`, unique `ServerAddress`; optional `ConnectionName` metadata narrows sends to one accepted connection. |
| `UdpOptions` | Local bind `Address` and `Port`; output also requires `RemoteAddress` and `RemotePort`. |
| `SerialPortOptions` | `PortName` required; defaults 9600-8-N-1, no handshake, DTR/RTS off. |

Pass `cancellationToken` into `SendDataFromInnerAsync`; custom inner endpoints must override `Task ReceiveDataAsync(ChannelDataContext data)` (never `async void`) and honor `data.CancellationToken`. Implement `ITransientChannelComponent` when a stateless inner endpoint needs a per-delivery DI scope.

## Management facade and companion workbench

Register `monica.AddDataChannelUI()` for `/datachannel-manage` and `/datachannel-manage/exceptions`, or inject `DataChannelFacade`:
- `GetManagementSnapshotAsync()` returns consistent per-channel status and exception summaries; `ModuleDataChannelOption.RecentExceptionToKeep` (default 10) bounds each channel's shared observable history pool (lifetime counts survive trimming and `ClearChannelExceptionsAsync(id)`).
- `ClearChannelExceptionsAsync(id)` clears retained observable records only—it never resolves or recovers a blocked/failed channel.
- Use opaque `ComponentKey` with `GetMiddlewareByKeyAsync<T>(channelId, key)` for runtime actions. `MessageDebuggerMiddleware` captures payloads before endpoint dispatch (captured messages do not prove downstream receipt; Simulate message tests formatter/filter/queue without dispatching).
