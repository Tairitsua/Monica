# DataChannel

Use DataChannel for a named pipeline whose two ends and middleware are owned by one running host. The Web host must call `app.UseMonica()` and `app.MapMonica()` after building the app.

`monica.AddDataChannel().UseSetup<TSetup>()` needs an ASP.NET Core web host and one or more singleton `IDataChannelSetup` contributors. Chain `UseSetup<TSetup>()` calls to compose pipelines from several selected integrations. Automatic setups declare once in registration order during `app.UseMonica()`; manual setups declare on their first explicit start; registering the same type again with the same declaring owner has no additional effect. Registering that type under conflicting owners fails composition. All automatic declarations finish before their pipelines are materialized or initialized. A host selecting role-owned connectors contributes only those roles' setup types through this same API; no combined wrapper setup is required.

An application-model host applies its startup fault policy to an automatic role-owned setup that fails during declaration or endpoint construction. Isolation retires every channel belonging to that role, including earlier successful setups. Duplicate channel identities, conflicting owners, failed rollback and exceptions from host configuration callbacks fail host startup. Host-owned setups also propagate their errors. A later role quarantine closes both delivery directions and explicit lifecycle commands, waits for admitted deliveries, then disposes endpoints. Healthy setups can restart while another role drains. A role-owned receiver should honor the delivery token so host shutdown can release an outstanding wait. To report a critical fault inside a delivery or endpoint lifecycle hook, call `IRoleFaultCoordinator.ReportRuntimeResourceFault` and allow the current operation to settle. Code outside the owned operation can await `ReportRuntimeResourceFaultAsync`. Repair the deployment input and restart the host to rebuild a quarantined role.


With `Application:AutonomousWork=false`, eligible setups are initially held before their constructors or `Setup` callbacks run. Ineligible owners are disabled and cannot be started manually. The DataChannel workbench at `/datachannel-manage` and `IDataChannelLifecycle` expose setup identity, owner, activation mode, lifecycle state, channel IDs and the latest operation failure. Channel IDs become known only after the selected setup declares them.

Explicitly start, stop or restart a selected setup through the workbench or `IDataChannelLifecycle`. Starting materializes only that setup and initializes its channels; other setups, hosted services, subscriptions, jobs, seeders and Outbox workers remain held. A failed or cancelled start stops every channel in that setup and reports cleanup failures. Stop drains and releases its endpoints while retaining definitions and diagnostic history. Restart reuses those definitions and frozen configuration; it does not rerun a successful setup or reload Startup options. An empty setup remains visibly empty. Lifecycle commands reject overlap; host shutdown cancels admitted startup and drains cleanup before retirement. A stopped setup must be started explicitly before a channel can be reinitialized or used for sending.

When Minimal APIs are enabled, `GET /channel-setups` lists setup evidence, and `POST /channel-setups/{id}/start`, `/stop`, or `/restart` invokes the same lifecycle through `DataChannelFacade`. Use the exact returned setup ID and URL-encode it. Resolve the facade from DI; direct construction now requires `IDataChannelLifecycle` from the same host instead of the optional `MonicaApplication` argument. `DataChannelInitializerService` is module-managed and is no longer directly constructed by consumers.

Runtime-first materialization supports components that do not implement `IApplicationBuilderConfigurable`. Components requiring startup-time middleware or HTTP route mapping, including Dapr binding endpoints, fail manual materialization explicitly before endpoint initialization. Use Automatic startup for those components. This limitation does not affect TCP, UDP, serial or native Kafka channels. Resource-dependent business APIs never start a held setup implicitly.

Each setup calls `IDataChannelRegistrar.Add` once per pipeline. Pipeline IDs must be unique across all declared setups in the host; duplicates fail before the new setup's materialization. Every pipeline needs an outer endpoint; the inner endpoint defaults to `DefaultChannelEndpoint`. Registration is confined to the setup callback and cannot be reopened by application callers. Runtime callers inject `IDataChannelManager`, fetch a host-owned channel, and call its send method.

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
await channel.SendDataFromInnerAsync("order-42");
```

The example needs `Monica.DataChannel.Providers.Kafka`, `Monica.DataChannel.Abstractions.Communication`, and `Confluent.Kafka`. The broker address and plaintext transport are illustrative for a local broker: `KafkaOptions` otherwise defaults to SASL plaintext with SCRAM-SHA-512, which requires credentials and broker support. `SendDataFromInnerAsync` enters the pipeline at its inner end and reaches the configured outer endpoint; `SendDataFromOuterAsync` travels the opposite direction. Transform middleware runs in the same configured order in both directions. Endpoint configuration middleware belongs to a separate stage outside that message transform chain. If no inner endpoint is set, it defaults to `DefaultChannelEndpoint`. Add DI-resolved middleware with `AddPipeMiddleware<T>()`, or use `groupId` on `IDataChannelRegistrar.Add(...)` and `IDataChannelManager.FetchGroup(...)` to organize related pipelines. After startup, inject `IDataChannelManager` and fetch an existing channel; the setup registrar is no longer mutable.

Duplicate IDs, late registration, or missing outer endpoints throw during setup/materialization. If sending fails, first check the channel ID and endpoint direction, then the provider's connectivity and the DataChannel exception diagnostics for that host. The package marks DataChannel as Labs; inspect the selected provider before promising durability or reconnection behavior.

## Native Kafka delivery

`KafkaOptions` selects one explicit topic and connection. Inputs additionally require a stable `ConsumerGroupId` shared by replicas of the same logical consumer. The default `AutoOffsetReset.Error` fails visibly when no valid committed offset exists. For an intentionally new local group, select `Earliest` explicitly. A migration must hand over the old topic, group and next offsets; choosing an offset-reset policy does not migrate offsets or reconcile previous failures.

Output accepts UTF-8 `string`, `byte[]`, `Memory<byte>`, `ReadOnlyMemory<byte>`, or a null tombstone. It preserves empty values and rejects arbitrary objects instead of calling `ToString()`. Serialize application envelopes with the host's `IJsonSerializerOptionsProvider` in transform middleware. Publication awaits broker persistence (`Acks.All`, idempotent producer) and propagates errors and delivery cancellation. Cancellation or a failed response can follow a broker write; applications must retain stable identity across retries and partial fanout. The two-minute `ProducerDeliveryTimeout` includes transport retry. Shutdown waits for admitted sends, flushes for `ProducerShutdownTimeout` (ten seconds by default), disposes the client even if flush fails, and reports outstanding deliveries as shutdown failure.

Before payload encoding the endpoint invokes the optional `IDataChannelPartitionKeyResolver`. Alternatively, transform middleware that serializes an envelope sets `KafkaMessageMetadata.OUTPUT_KEY_METADATA_KEY` (`Kafka.Key`) in its metadata bag before replacing the original payload. The override accepts strings or bytes; explicit null means an unkeyed record. Without either an override or resolver, the legacy CLR-type-name fallback remains for ordinary transport callers. A resolver returning no key produces an unkeyed message. Use explicit stable business keys when order matters. `KafkaOptions.Partitioner` is an optional thread-safe native callback for applications that must preserve a previous transport's partition mapping; key equality alone does not guarantee equal mapping across producer libraries. Broker partition-count changes also affect mapping.

Set `KafkaMessageMetadata.OUTPUT_HEADERS_METADATA_KEY` (`Kafka.Headers`) to an `IEnumerable<KafkaMessageHeader>` to supply raw headers, including duplicates, empty values and null values. Otherwise the endpoint emits the legacy `Type` header. Input stores a detached `KafkaMessageMetadata` under `KafkaMessageMetadata.METADATA_KEY` (`Kafka`): authoritative topic, partition, offset, timestamp, raw key bytes and the ordered raw header list. Headers cannot overwrite broker fields, and pipeline code never receives a consumer client. `InputPayloadFormat` defaults to strict UTF-8 text for existing text adapters; select `KafkaInputPayloadFormat.RawBytes` for binary or application-controlled decoding. Null tombstones and empty values reach the application in either format; invalid UTF-8 is a processing failure.

Inputs require `EnableAutoCommit = false` (the default). The endpoint also disables automatic offset storage. One dedicated owner performs native polling, assignment handling, pausing, resuming and commits. It queues records in arrival order per partition and runs at most `MaxConcurrentPartitions` workers (four by default). A partition starts its next record after the current record's offset has been committed. `MaxBufferedMessages` bounds retained application records, including queued records and active or retired work (64 by default, at least the worker count). Reaching this limit pauses fetching. Capacity-based pauses clear when the total drops to half the limit rounded down, so a single commit does not repeatedly discard the native prefetch queue. Polling continues during processing and backpressure to service group callbacks. Native fetching has a separate queue target (`ConsumerQueuedMaxMessagesKbytes`, 64 MiB by default). Kafka can return a first batch exceeding fetch targets. Configure fetch and message limits with broker limits for large payloads.

An input retains the head of each owned partition during processing. After `ProcessingMaxAttempts` (default 3, with `RetryDelay` defaulting to 1s), `KafkaOptions.ProcessingFailureAction` selects its disposition. In the pipeline inspector, open **Endpoints** to see the configured action and total attempts for a receiving Kafka endpoint. The capture shows successful and skipped message counts separately, the destination and forwarded count for dead-letter delivery, and the offset of each blocked partition.

| Action | Behavior after exhaustion |
| --- | --- |
| `Block` (default) | Retain the uncommitted position and report the partition as blocked until repair and reinitialization. Other partitions can continue. |
| `LogAndSkip` | Log the exception, message ID when known, key and broker position. Commit the next offset and continue on the same partition. |
| `DeadLetter` | Publish the original key, bytes and ordered headers to the configured `DeadLetterTopic` on the same cluster. Retry handoff until Kafka confirms persistence, then commit the source offset. |

Quarantining the input channel's role stops new partition workers. The poll owner finishes pending offset commits for successful deliveries while it still owns their partitions. Host shutdown or partition loss can end that wait and cause replay. A delivery that fails while the role drains retains its uncommitted offset under every failure action, so the restarted consumer can replay it.

Provision the dead-letter topic with space for the original record plus diagnostic headers. The added `monica-dlq-*` headers carry source topic, partition, offset, consumer group, original timestamp when available, and the exception type and message. Recovery after a crash between handoff and commit may publish again. Use the source group, topic, partition and offset to recognize duplicates. Management snapshots expose `SkippedMessages` and `DeadLetteredMessages` separately from successful processing, after their source offsets commit.

Only the current owner with an active delivery token can acknowledge. A transient commit failure retries the same next offset. Rebalance revocation/loss fences ownership before cancellation, rejects stale completions, and waits for the old local worker before dispatching that partition again. Another replica can replay before the old worker honors cancellation: use database concurrency rules and a durable receipt in the same transaction as business writes and Outbox intents. Transport acknowledgment alone does not provide exactly-once side effects.

Reinitialization cancels and drains the old runtime before creating new clients, then replays from committed offsets. Shutdown drains all workers and cancellation callbacks before disposing the consumer or inner endpoint; a handler that ignores cancellation can delay shutdown. The current native client is disposed without `Close`, matching the EventBus provider's librdkafka LeaveGroup workaround; reassignment can therefore wait for the session timeout rather than immediate graceful departure. Management metadata exposes detached `KafkaConsumerSnapshot` counts, state and blocked partition/offset evidence, excludes SASL credentials, and never treats clearing exception history as acknowledgment or recovery. Under `Block`, repair the underlying condition before reinitialization.

`IKafkaDataChannelClientFactory` is the external-client test seam registered by the module. An override must return distinct endpoint-owned clients, apply raw-byte serializers/deserializers, and invoke `KafkaConsumerCallbacks` synchronously on the consumer owner during native calls. Keep the production endpoint, pipeline, host lifecycle and application transaction in tests; replace only the network boundary.

## Optional Dapr binding integration

`Monica.DataChannel` does not reference Dapr SDK packages or activate a Dapr module. Native Kafka, raw transports, the management UI, and the generic `IDataChannelPartitionKeyResolver` remain in this core package. Applications that still use Dapr bindings must reference **`Monica.DataChannel.Dapr`** and explicitly select its integration:

```csharp
using Monica.DataChannel.Dapr.Providers;

public sealed class DaprOrderChannelSetup : IDataChannelSetup
{
    public void Setup(IDataChannelRegistrar channels) => channels.Add(
        "orders", pipeline => pipeline.SetOuterEndpoint(
            new DaprBindingOptions(EDaprBindingType.Kafka, ConnectionDirection.Input)
            {
                InputListenerRoute = "/bindings/orders"
            }));
}

builder.AddMonica(monica => monica.AddDataChannel()
    .UseDaprBindings()
    .UseSetup<DaprOrderChannelSetup>());

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
```

The example also needs `Monica.Modules`, `Monica.Core.Modularity.Extensions`, `Monica.DataChannel.Abstractions`, and `Monica.DataChannel.Abstractions.Communication`. The default inner endpoint ignores received messages; configure a real inner endpoint for application processing. `UseDaprBindings()` includes `ModuleDataChannelDapr`, the existing Dapr SDK client module, and its sidecar health monitoring. It does not create a sidecar or provision components. Configure the host's SDK/health policy with `AddDaprClient(...)` when needed. Core DataChannel setup and UI do not load this integration through reflection or automatic assembly discovery.

MQTT and Kafka options accept one input or output direction. Input requires `InputListenerRoute` matching the Dapr component's route, and output requires `OutputBindingName` matching its component name. A binding callback awaits the pipeline before returning success, preserving Dapr acknowledgment behavior; a failed pipeline must be retried or handled according to the component's delivery policy. Callback request cancellation reaches the pipeline, and output sends pass delivery cancellation to the SDK. Cancellation can follow an external write, so retries still require stable message identity.

Each input route belongs to one binding endpoint in a host. Reusing the endpoint during mapping is idempotent; another pipeline claiming the same route fails composition. Separate hosts may use the same route. Receive diagnostics reuse the core DataChannel snapshot/filter and decorate `Message.Receive.*` metadata without duplicating diagnostic state or partition strategy.

For output, `EnableOutputPartitionMetadata` defaults to `true`: when the core `IDataChannelPartitionKeyResolver` returns a nonempty key, the SDK call carries the existing `mo-partition-key`, `partitionKey`, and `key` metadata keys defined by `DataChannelPartitionConstants`. Without a resolver or key, no partition metadata is emitted. `EnableInputDispatcher` defaults to `false`. Enabling it offers callbacks to an optional host-owned, concurrency-safe `Monica.DataChannel.Dapr.Abstractions.IDaprBindingInputDispatcher`; returning `true` must mean processing finished or durable acceptance completed, because the HTTP success acknowledges that callback. The token passed to its `next(context, cancellationToken)` continuation becomes that pipeline delivery's token, including when the dispatcher supplies a replacement context. Returning `false`, or omitting the service, continues through the ordinary pipeline.

This extraction changes the assembly and public namespaces. Replace `Monica.DataChannel.Providers.DaprBinding` with `Monica.DataChannel.Dapr.Providers` for `DaprBindingEndpoint`, `DaprBindingOptions`, and `EDaprBindingType`. Move dispatcher imports from `Monica.DataChannel.Abstractions.Partitioning` to `Monica.DataChannel.Dapr.Abstractions`. Add the new package reference and `UseDaprBindings()` selection; update any persisted assembly-qualified component identities. Core contains no compatibility forwarder that restores a Dapr dependency. Applications using `Monica.Dapr` directly retain its existing explicit providers independently of DataChannel.

## Initialization and management evidence

`DataChannel.ReInitialize(cancellationToken)` runs the real communication endpoint initialization. It shares the host's serialized setup lifecycle boundary; concurrent lifecycle commands throw `InvalidOperationException` rather than reporting early success. An admitted attempt clears `IsInitialized` while `IsInitializing` is true. Success retires the attempt as initialized and clears `IsNotAvailable`; failure or cancellation retires it as uninitialized and unavailable. Caller cancellation propagates after rollback stops the outer endpoint before releasing the inner endpoint, without reusing the cancelled initialization token. Cleanup failures are recorded while the original initialization failure remains the caller's result. A failed transient endpoint initialization can be retried, because the proxy marks initialization complete only after success and resets its disposal latch after recovery.

Endpoints remain owned by the host. Initialization and host shutdown share one lifecycle boundary: shutdown cancels and awaits the admitted initialization attempt, stops ingress at the outer endpoint, then releases the inner endpoint even if another endpoint fails to stop. Repeated shutdown calls observe the same cleanup completion and its original aggregated endpoint failures; they do not repeat endpoint teardown or hide a failed shutdown. Shutdown retires the pipeline permanently; subsequent initialization throws `ObjectDisposedException`. Failed initialization rollback is retryable and does not retire the pipeline. TCP, UDP, and serial endpoints close their previous resources before reinitializing and await their owned receivers during shutdown. An initialized pipeline is not a claim of remote transport health or successful message delivery.

Add the companion UI with `monica.AddDataChannelUI()` alongside the configured `AddDataChannel().UseSetup<TSetup>()` registration. Its directory is `/datachannel-manage`; `/datachannel-manage/exceptions` focuses on retained exception evidence. Host/UI operations use `DataChannelFacade` directly. The DataChannel module requires the result-envelope module for its Minimal API responses, so the smallest configured DataChannel host needs no unrelated module to execute `GetResponse()`.

The directory groups channels under their owning setups and offers a flat ranking with `view=flat`. The exception view compares retained occupancy with lifetime counts and the most recent retained record. Search, filters, sorting, and exact channel scope use URL parameters. For example, `/datachannel-manage/exceptions?channel=orders&inspect=orders&tab=exceptions` scopes the ledger and opens the matching evidence drawer. Opening a drawer adds a history entry, and switching its tab, selecting a record, or extending the retained subset updates that entry. A later read failure keeps the previous complete management capture visible with its original capture time.

```csharp
var result = await facade.GetManagementSnapshotAsync(cancellationToken);
if (result.IsFailure())
{
    // Preserve the previous capture and present the refresh failure.
    return;
}

var capture = result.Data
    ?? throw new InvalidOperationException("A successful management read must include a capture.");
var channelEvidence = capture.Channels.Single(channel => channel.Id == "orders");
var exceptionEvidence = capture.ExceptionSummary.ChannelSummaries.Single(channel => channel.ChannelId == "orders");
```

`facade` is a scoped, DI-resolved `DataChannelFacade`. Directory and exception summary share one tracker capture per channel, with UTC capture times and exact group IDs. Tracker counters and retained entries are consistent within that read; different channels, component metadata and externally mutable values are independent reads. A failed management read does not return partial success. Existing status, exception-detail and exception-summary methods also return detached evidence and use the lifetime exception counter consistently.

`ModuleDataChannelOption.RecentExceptionToKeep` defaults to 10 and bounds each channel's **shared observable history**, including ordinary records and exceptions. Current exception counts describe the retained subset; lifetime totals count exception occurrences and survive both trimming and clearing. `GetChannelExceptionsAsync(id, count)` separates the requested recent detail subset from the complete retained count. Its source fields are empty when provenance was not recorded; an exception's CLR type does not identify the failing component. Complete exception messages and stack evidence remain available, including a capture error when a custom exception cannot render its evidence.

Both pages use a right-side evidence drawer with Pipeline, Endpoints, Middleware, and Exceptions tabs. The Exceptions tab initially requests up to 10 recent records. Load all expands to the captured retained count, capped by the channel's shared pool capacity. An exact record sequence can resolve beyond the initial subset while its record remains retained. The ledger can search type and message text from its captured retained records, while the drawer searches the current detail subset. Stack text uses the shared diagnostic-text viewer in `$monica-infra-ui` (`references/stack-trace.md`) for wrapping and exact-payload Copy. The drawer owns vertical scrolling.

`ClearChannelExceptionsAsync(id)` calls the tracker's actual `ClearHistory()`: it deletes all retained observable records for that channel, including ordinary records, while preserving lifetime counters and endpoint state. It does not acknowledge, resolve or recover a channel failure.

## Component identity and debugger ownership

`PipelineComponentInfo` freezes component metadata and information values into `DataChannelValueSnapshot(TypeName, Json, CaptureError)`. JSON is complete, readable Unicode evidence with enum names and preserved nulls; getters or serializers that fail produce local capture-error evidence. No component, configuration object or nested mutable value is retained by the capture. Normalized CLR display names and explicit assembly-qualified identities describe the declared concrete type, including for transient proxies.

Structured metadata and debugger payloads reuse the shared JSON viewer in `$monica-infra-ui` (`references/json.md`), with neutral plain-text fallback and exact-source copy.

Use `Stage` and zero-based `Ordinal` to present actual pipeline membership and processing order. Component classification alone does not identify its stage. Use its opaque `ComponentKey` with `GetMiddlewareByKeyAsync<T>(channelId, componentKey)` for a real host-owned action. Repeated or same-short-name components have distinct keys; `GetMiddlewareAsync<T>(channelId, name)` rejects ambiguous names. Replacing or removing a component retires its old slot key, and subsequent captures issue keys for current components. Callers own synchronization when mutating public endpoint references or middleware lists. Action resolution never invents a persistent instance for transient components. `CanDebugMessages` includes derived persistent `MessageDebuggerMiddleware` registrations; transient debugger-shaped components have no persistent host queue to inspect.

Use `EndpointDirection` for the endpoint's configured direction when it exposes typed communication options and `IsDebuggerActive` for the persistent debugger's captured state. An endpoint without typed configuration has unknown direction. A bidirectional pipeline executes the transforms in the same order from either side. An initialization failure may carry its own captured message independent of the bounded history.

The debugger's Start/Stop, keyword filter, queue capacity and Clear controls operate on its real host-owned capture. `GetDebugMessageSnapshots()` returns immutable payload and metadata evidence frozen at middleware capture time, in queue order, with a monotonic sequence that survives Clear. A selected capture remains valid after trimming or clearing. The legacy `GetDebugMessages()` view exposes live raw/nested values and is not frozen or export-safe evidence. Closing the UI inspector retires its polling, while host capture keeps its existing state; another inspector must not stop that shared capture accidentally. The debugger observes messages before target endpoint dispatch, so a captured payload does not prove downstream receipt.

The Simulate message action is available while capturing. It puts a labeled sample through the selected debugger's formatter, filter, and bounded queue. It does not dispatch through the channel or to an endpoint.

## Raw transport pipelines

TCP, UDP, and serial providers accept `byte[]`, `Memory<byte>`, `ReadOnlyMemory<byte>`, or a UTF-8 `string`. They preserve byte payloads and reject other payload types. Their input is a raw stream chunk or UDP datagram: framing, circuit routing, persistence, retries, and protocol acknowledgements belong to the application. A successful send means the local transport write completed; it does not prove that the remote application received the message. Failed or canceled writes may have transmitted some bytes, so retry policy must account for duplicates. Disconnected TCP sends and TCP server sends with no matching client fail instead of reporting success. The framework never recursively retries an application send.

| Provider options | Required configuration and behavior |
| --- | --- |
| `TcpClientOptions` | Set `IsClient = true`, a unique `ClientAddress.Key`, and `ConnectedExtend.Address` containing host and port. `IsMainConnected = true` enables input from a primary connection. Each client reconnects its own configured peer with a two-second delay; one circuit disconnecting does not change another circuit's receive role. The application handles durable delivery retry. |
| `TcpServerOptions` | Set `IsServer = true` and `ServerAddress` containing a unique listener name plus local IP address and port. `LocalEndpoint` exposes the bound address, including an ephemeral port. A send targets only this listener's accepted connections; optional `ConnectionName` context metadata narrows it to one connection. Existing primary/standby selection groups accepted peers by network prefix. |
| `UdpOptions` | `Address` and `Port` are the local IP bind address and port. Output directions additionally require `RemoteAddress` and `RemotePort`. `LocalEndpoint` exposes the bound address. One pipeline owns each listening socket; dispatch multiple logical circuits after receipt. |
| `SerialPortOptions` | `PortName` selects hardware. Defaults are 9600 baud, 8 data bits, no parity, one stop bit, no handshake, and DTR/RTS disabled. Set hardware properties explicitly for the device. A port failure remains observable until reinitialization. |

Pass cancellation with `await channel.SendDataFromInnerAsync(bytes, cancellationToken)`. The token supplied at pipeline entry owns the entire delivery: transform middleware can replace the context, but cannot replace its delivery cancellation. The pipeline restores the original token on every transformed context and checks it between transforms and before and after endpoint delivery. Custom inner endpoints override `Task ReceiveDataAsync(ChannelDataContext data)` and pass `data.CancellationToken` to their asynchronous work. Do not use `async void ReceiveData`: that returns before delivery completes and loses pipeline failure propagation. Raw transport receivers await each pipeline callback, making failures observable before handling the next chunk. Shutdown stops the outer receiver before disposing the inner endpoint, so awaited inner work can finish through its canceled receive token. Implement `ITransientChannelComponent` on a stateless inner endpoint when its collaborators need a per-delivery DI scope; keep stream-framing state in a host-owned service keyed by connection. TCP input metadata includes a `ConnectionEpoch` GUID that changes with every socket connection; reset any incomplete frame when it changes so a new stream cannot complete a previous session's partial frame.

Serial setup uses `Monica.DataChannel.Providers.Serial`:

```csharp
channels.Add("messages", pipeline => pipeline
    .SetOuterEndpoint(new SerialPortOptions { PortName = "COM1", BaudRate = 9600 })
    .SetInnerEndpoint<MessageReceiveEndpoint>());
```

These transports do not provide a durable queue or a receipt protocol.

Source and behavioral checks: `Monica.DataChannel/Modules/ModuleDataChannel.cs`, `Monica.DataChannel/Abstractions/IDataChannelSetup.cs`, `IDataChannelRegistrar.cs`, `IDataChannelManager.cs` and `IDataChannelLifecycle.cs`, `Monica.DataChannel/DataChannel.cs`, `Monica.DataChannel/Pipeline/ChannelPipeline.cs`, `Monica.DataChannel/Pipeline/TransientProxy.cs`, `Monica.DataChannel/Facades/DataChannelFacade.cs`, `Monica.DataChannel/Middlewares/MessageDebuggerMiddleware.cs`, `Monica.DataChannel/Providers/Kafka/KafkaOptions.cs`, the `Providers/TCP`, `Providers/UDP`, and `Providers/Serial` implementations, and the real-host scenarios under `tests/Test.Monica.DataChannel/`, including `Modules/ModuleDataChannelTests.cs`, `Modules/DataChannelLifecycleTests.cs`, `Pipeline/ChannelPipelineTests.cs` and `Providers/TransportEndpointTests.cs`, `Providers/Kafka/KafkaConsumerTests.cs` and `Providers/Kafka/KafkaProducerTests.cs`.
