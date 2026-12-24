# DataChannel

Use DataChannel (Labs) for a named bidirectional pipeline whose endpoints and middleware are owned by one running .NET host.

A Generic Host declares and starts automatic channels through hosted services. In a web host, call `app.UseMonica()` and `app.MapMonica()` for HTTP components and management endpoints. `Monica.DataChannel` includes built-in UDP and TCP support; install `Monica.DataChannel.Serial` for serial ports, `Monica.DataChannel.ActiveMQ` for OpenWire, or `Monica.DataChannel.Kafka` for Kafka. TCP setups call `AddDataChannel().UseNetworkTransport()` to register the host-owned connection registry. Install `Monica.DataChannel.UI` for the operator workbench.

## Register setups and send messages

Register each setup with `AddDataChannel().UseSetup<TSetup>()`. Within its callback, declare an ID, two endpoints and the allowed flow. An application's receiver may accept a different type from its writer.

```csharp
public sealed class OrderChannelSetup : IDataChannelSetup
{
    public void Setup(IDataChannelRegistrar channels) => channels.Add(new ChannelOptions
    {
        Id = "orders",
        Local = new WriterEndpoint<KafkaOutboundMessage>(),
        Peer = new KafkaOptions
        {
            BootstrapServers = "localhost:9092",
            Topic = "orders",
            SecurityProtocol = SecurityProtocol.Plaintext
        },
        Flow = ChannelFlow.LocalToPeer
    });
}

builder.AddMonica(monica => monica.AddDataChannel().UseSetup<OrderChannelSetup>());
var writer = manager.GetWriter<KafkaOutboundMessage>("orders");
await writer.WriteAsync(new KafkaOutboundMessage("order-42"u8.ToArray()), cancellationToken);
```

- `PeerToLocal` runs `ToLocalMiddleware` top to bottom before calling the local receiver. `LocalToPeer` runs `ToPeerMiddleware` top to bottom before sending to the peer. `Duplex` enables both directions on the same connection. The framework derives the provider direction from the flow. `ApplicationEndpoint<TReceiver, TWrite>` accepts an independent receiver and writer type. A disabled receiver stays inactive.
- Use `Middleware.Use<TStep>(options)` for one registration-local configuration. `IChannelMiddleware<TIn,TOut>` returns the next value. Its other dependencies and the `IChannelReceiver<T>` share one async DI scope per delivery attempt. Each registration has its own instance and the framework releases them in reverse order before reporting completion. A direct provider-to-provider delivery omits the business scope. A typed Kafka filter may return `FilterResult.Filtered(reasonCode)` only on the path to Local. Broker-confirmed filtered records have their own counter.
- `DataChannelRegistrationValidator.Validate(definitions)` reports duplicate IDs, incompatible message types and invalid local options before a connection opens. The host also checks available DI registrations. Treat local option objects as immutable. Observe typed stages by direction and ordinal. Register a capture point with `Middleware.Use<MessageDebugger<T>>(new CaptureOptions())`. Capture starts paused. While active, the stage freezes the full runtime message as JSON before the next step and retains the latest `MaxMessages` (default 32). Choose the count for the actual payload size and authorize operators for the full content. Closing the dialog does not stop capture.
- Typed Kafka input is `KafkaInboundMessage`; a null value represents a tombstone and an empty value represents a zero-length record. `KafkaOutboundMessage` carries the raw value, optional key and ordered headers. Typed UDP input is a `UdpDatagram` with its sender, TCP emits `TcpChunk` and accepts `TcpWrite`, serial uses `ReadOnlyMemory<byte>`, and OpenWire text channels use `string`. TCP and serial framing factories create a decoder per socket epoch or port opening. UDP frames each datagram independently unless consecutive datagrams from the same sender are explicitly enabled.
- On shutdown a typed channel closes admission in both directions, keeps targets available for admitted sends and permits source acknowledgement. `DrainTimeout` defaults to 30 seconds and requests cooperative cancellation when it expires. A target can have accepted a send whose source offset later replays.
- Existing builder setups still use `SetOuterEndpoint`, `SetInnerEndpoint`, `ChannelDataContext` and the same registered transforms in both directions. Existing byte/string and metadata conventions below apply to that API.
- With `Application:AutonomousWork = false`, setups stay `Held` until explicitly started in the host. Use `IDataChannelLifecycle.StartSetupAsync(setupId, stoppingToken)` with an ID from `GetSetups()`. Components that map HTTP middleware or routes during startup require Automatic startup. TCP, UDP, serial and Kafka support manual start.
- Declaration and materialization failures abort startup. Both role-owned and host-owned untyped channels pass host shutdown cancellation to deliveries. Typed generations drain independently.
- Endpoint initialization failures affect individual channels. Mixed results yield `PartiallyRunning`, all failures yield `Failed`, and empty setups are `Running`. Explicit Start reports failure but keeps successful peers. Cancellation undoes only new starts.
- No automatic retry follows partial startup. After repair, `StartSetupAsync` retries missing channels. `ReInitializeChannelAsync` replaces one. Stop and Restart affect the whole setup.
- Reopening requires confirmed cleanup. Retain unresolved handles for retry. Restart the host if rollback lost ownership. Transient endpoints share a scope across initialization and disposal. Status and metadata reads never activate a transient component.

## Recover outbound writes

Use `WriteAsync` for ordinary sends. It propagates failures and cancellation. TCP client and server `WriteTimeout` defaults to 30 seconds per target, including the lock wait. A shorter caller deadline wins. Cancellation before I/O leaves the connection alone. Interrupted writes retire that socket to protect the next frame, which also interrupts reads on a duplex connection. Reconnecting never replays a message.

For persistent queues, uncertain writes or a custom writer, see [recover outbound writes](data-channel-recovery.md).

## ActiveMQ OpenWire

Queue input and output use `QueueName` and can omit `ClientId`. Duplex channels use separate sessions on one connection.

Input with `TopicName` creates a durable subscription. Supply a stable `ClientId` per replica and a nonblank `SubscriptionName` (default `ActiveMqOptions`). Missing identity fails before connection. Reuse both across restarts. Closing the connection preserves the subscription and its offline messages. Changing either value creates a separate subscription.

## Native Kafka delivery

Declare Kafka DataChannel topics, including dead-letter topics, or provision them externally before use; see `$monica-application-deployment` (`references/05-kafka-topic-delivery.md`).

`KafkaOptions` defaults to SASL plaintext (`SCRAM-SHA-512`) and `AutoOffsetReset.Error` (fails visibly without a committed offset; set `Earliest` explicitly for new local groups).

- **Output:** accepts UTF-8 `string`, `byte[]`, `Memory<byte>`, `ReadOnlyMemory<byte>`, or null tombstone (`Acks.All`, idempotent producer, `ProducerDeliveryTimeout` 2 min, `ProducerShutdownTimeout` 10 s). Set partition keys via `IDataChannelPartitionKeyResolver` or metadata `KafkaMessageMetadata.OUTPUT_KEY_METADATA_KEY` (`Kafka.Key`); set raw headers via `KafkaMessageMetadata.OUTPUT_HEADERS_METADATA_KEY` (`Kafka.Headers`).
- **Input:** `EnableAutoCommit = false` is required. Processing is serial within each partition. Successful deliveries and terminal dispositions advance an explicit checkpoint. The owner commits across partitions after 64 completions (`CommitBatchSize`), after 250 ms (`CommitInterval`), or on idle polling. Completed business effects can replay until the broker confirms their checkpoint. `MaxUncommittedMessages` bounds active and unconfirmed work (default 256). Set `CommitBatchSize = 1` to require a confirmed commit before the next delivery in the same partition. Normal revocation attempts a final commit for the revoked partitions. Lost ownership discards their local checkpoints.
- **Input scheduling:** Up to `MaxConcurrentPartitions` partitions run concurrently (default 4). The consumer reads on demand and continues polling for assignment changes during slow processing. A busy partition can pause independently while others progress. Application buffering includes active work and is bounded by `MaxBufferedMessages` (64) and `MaxBufferedBytes` (64 MiB of keys, values and headers). One larger record can run alone. A record that does not fit is retried after its partition drains the admitted backlog and capacity is available. The native prefetch queue has its own budget. Set `ConsumerReceiveMessageMaxBytes` to accept a large framed response with smaller routine fetch targets. `InputPayloadFormat` defaults to strict UTF-8 text (`RawBytes` for binary).
- **Kafka diagnostics:** the endpoint sheet shows buffer bytes, workers, backpressure and pending confirmations. Commit errors clear on confirmation or revocation. Read lag in the Kafka console. `KafkaConsumerSnapshot.IsAvailable` requires `Polling` after assignment. See [Kafka recovery evidence](event-bus-diagnostics.md#separate-registration-state-from-transport-health).
- **Processing retries & disposition:** after `ProcessingMaxAttempts` (default 3, `RetryDelay` 1 s), `ProcessingFailureAction` selects:

| Action | Behavior after exhaustion |
| --- | --- |
| `Block` (default) | Keeps partition offset uncommitted and marks the partition blocked until repair and reinitialization (other partitions continue). |
| `LogAndSkip` | Logs details, commits the next offset, and continues. |
| `DeadLetter` | Confirms publish to same-cluster `DeadLetterTopic` (with `monica-dlq-*` diagnostic headers), then commits source offset. |

- Rebalances and crashes can replay uncommitted records; keep business writes idempotent. Replace only the network boundary in tests through `IKafkaDataChannelClientFactory`.

## Raw transport pipelines (TCP, UDP, Serial)

For legacy pipelines, TCP, UDP, and serial endpoints accept `byte[]`, `Memory<byte>`, `ReadOnlyMemory<byte>`, or UTF-8 `string`. Typed channels use the provider contracts above. A protocol that spans reads supplies `ChannelFraming` on its transport. Network and serial transports do not provide a durable queue or receipt protocol.

| Options | Key configuration and behavior |
| --- | --- |
| `TcpClientOptions` | `IsClient = true`, unique `ClientAddress.Key`, `ConnectedExtend.Address` (`host:port`), and `IsMainConnected = true` to receive input on this outbound connection. Reconnects every 2 s. Check `ConnectionEpoch` metadata to reset partial stream frames on reconnect. |
| `TcpServerOptions` | Set `IsServer = true` with a unique `ServerAddress.Key`. Every accepted peer delivers input independently, even on the same subnet. Each connection has its own decoder. For redundant feeds, use application message identities to deduplicate. Bind failures fail initialization. A socket error while accepting a connection logs a warning and retries on the same listener after 2 s. Stopping cancels the wait. Optional `ConnectionName` metadata targets one accepted connection. |
| `UdpOptions` | Local bind `Address` and `Port`; output also requires `RemoteAddress` and `RemotePort`. |
| `SerialPortOptions` | Requires `PortName`. Defaults to 9600-8-N-1, no handshake, DTR/RTS off. A read failure or EOF stops reception and marks the channel unavailable. Reinitialize after restoring the port. |

Pass `cancellationToken` into `SendDataFromInnerAsync`; custom inner endpoints must override `Task ReceiveDataAsync(ChannelDataContext data)` (never `async void`) and honor `data.CancellationToken`. Implement `ITransientChannelComponent` when a stateless inner endpoint needs a per-delivery DI scope.

## Management facade and companion workbench

The **Endpoints** tab and `OutputStatus` show availability, waiting and active writes, their oldest ages, completions and failures since initialization. Heartbeats and middleware rejections are excluded. Set alerts from outstanding work and progress. An idle channel alone is no evidence of a fault. The `Monica.DataChannel` meter reports `monica.datachannel.writes` and `monica.datachannel.write.duration` (seconds) by direction and result. All typed and untyped deliveries emit `monica.datachannel.deliveries` and `monica.datachannel.delivery.duration` when collected. Subscribe to the `Monica.DataChannel` activity source for `channel.deliver` spans. Each span carries the channel identity, direction and outcome. The metric dimensions stay limited to direction and outcome.

Grant `DataChannel.View` for status and history, `DataChannel.Operate` for setup lifecycle and reinitialization, and `DataChannel.Manage` for clearing retained exception history. `DataChannel.Debug` permits live middleware access and control of payload capture. Limit it to operators trusted with the full message. The scoped `DataChannelFacade` checks each operation, including debugger lookups after a channel rebuild.

When an endpoint starts a finite configuration adjustment, capture the host's `DataChannelInitializationContext.Current` in `InitAsync` before returning. The facade snapshots the operator, including an anonymous circuit. Use `using var caller = initiator?.UseOperator();` only around the adjustment. A trusted application may supply a service account when `initiator.IsAutomatic` is true. A missing initiator carries no authority. Never keep the initiator or caller on a long-lived channel worker.

For external monitoring, select `monica.AddDataChannel().UseManagementApi()`. Grant `DataChannel.View` for `GET /channel-setups`, `GET /channels`, `GET /channels/exceptions/summary` and `GET /channel/{id}/exceptions?count=10&registrationId={registrationId}`. Encode the channel ID as one path segment. Setup commands, reinitialization and clearing history stay in process. The registration is independent of HTTP endpoints contributed by channel setups.

Register `monica.AddDataChannelUI()` for `/datachannel-manage` and `/datachannel-manage/exceptions` on the Console surface. The workbench shows setup and channel status and supports authorized history clearing and debugging. Run setup commands and `ReInitializeChannelAsync` through `DataChannelFacade` in host code. Use a host-owned lifetime for commands that should continue after the operator leaves. Shared Shell navigation is optional. The directory and exception ledger use `q` for search. Load the timeline before searching messages across channels. Inside an exception inspector, `recordQ` searches the retained records independently.

For untyped capture, pause the listener to edit the keyword and queue depth (1 to 1000). Invalid edits survive polling and block restart. Typed capture keeps its configured capacity. To inspect channels from code, inject `DataChannelFacade`.
- `GetManagementSnapshotAsync()` reads status, `Inbound` and `Outbound` delivery progress, and per-registration exception summaries. Use `GetChannelDetailsAsync(id, registrationId)` for component metadata, or `GetChannelExceptionsAsync(id, count, registrationId: registrationId)` for newest-first evidence. Both views use `DataChannelStatusInfo.RegistrationId`. A completed delivery means the receiver returned successfully. Confirm application-level acceptance from business records.
- Register `monica.AddExceptionMonitor()` to retain qualifying local exception logs. `MaxRetainedPerInstance` defaults to 10. A null `Exceptions` summary means retention is disabled. `Incomplete` signals a collection gap. Filters and capacity limit the evidence. Ordinary logs consume no exception slots.
- Use native `ILogger<T>`. Let exceptions that leave a delivery reach the pipeline, which logs once with direction, stage and component. When an endpoint handles an exception and continues, log it once at that catch site with `logger.LogError(ex, "Decode failed on {ChannelId} {ChannelInstanceId}", Pipe.Id, Pipe.InstanceId)`. Typed receivers use `context.ChannelId` and `context.InstanceId`. Avoid payloads and credentials. The registration ID survives endpoint reinitialization and changes when the pipeline is replaced.
- Check `IsNotAvailable` alongside `IsInitialized`. Initialization can complete after an endpoint has already reported a failure. The next attempt clears the previous flag before starting endpoints.
- `ClearChannelExceptionsAsync(id, registrationId)` rejects a stale registration. Clearing removes retained exceptions for that registration only. Lifetime counts and the resource state remain unchanged.
- Typed steps expose direction, message types, generation and a stable `SlotKey` for workbench links. For example, `/datachannel-manage?inspect=orders&debugger=to-local%231` opens the first inbound sampling slot across channel rebuilds. `debugger=1` opens the default sampler. Local options can opt into a safe diagnostic projection with `IChannelMiddlewareOptions.GetDiagnostics()`. A stage’s filtered count measures evaluations. Kafka separately reports filters confirmed by the broker.
- Use the current opaque `ComponentKey` with `GetMiddlewareByKeyAsync<T>(channelId, key)` for runtime actions. `MessageDebuggerMiddleware` captures payloads before endpoint dispatch (captured messages do not prove downstream receipt; Simulate message tests formatter/filter/queue without dispatching).
