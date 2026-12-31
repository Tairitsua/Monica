# Inspect EventBus diagnostics

Grant `EventBus.View` for inspection through the scoped `EventBusFacade`, the change feed and the workbench. `EventBus.Manage` controls activation, deactivation, unsubscription and test tools including listener changes and publishing. A test publish can reach real subscribers. Ordinary application publishers and consumers retain their own execution rules.

The module option inspector calls the scoped `ModuleDiagnosticsFacade.GetModuleOptionsAsync(...)`. Grant `ModuleSystem.View` to readers who need this evidence. Event publishing and consumption use their own runtime contracts.

`monica.AddEventBusUI()` (package `Monica.EventBus.UI`, no Kafka dependency) adds the five-page EventBus workbench on the Console surface with Localization. Add `monica.AddUIShell()` only for shared Shell navigation. Query links and inspector URLs resolve under the host path base. Local diagnostics and targeted local delivery require no distributed provider. Complete a web host with `app.UseMonica()` and `app.MapMonica()`, and grant the permissions required by the workbench. The pages call `EventBusFacade` in process.

```csharp
builder.AddMonica(monica =>
{
    monica.AddEventBusUI(options => options.TestListenerMessageLimit = 20);
});
```

## Workspaces and routes

| Route | Purpose |
| --- | --- |
| `/events` | Overview joining host handler registrations with topic runtime status. |
| `/events/providers` | Configured local/distributed/keyed buses and protected option inspection. |
| `/events/subscriptions` | Handler filtering by exact `(ServiceKey, TopicName)` and lifecycle actions (`EventSubscriptionId`). |
| `/events/changes` | Circuit-local observed registry changes (newest 100 retained) and dropped-notification counts. |
| `/events/tools` | Standalone publish/listen tests and targeted local handler delivery. |

Use `q` for a subscription search and `exactKey=1&key=orders` to restrict it to the `orders` service key. With `exactKey=1`, an omitted or empty `key` matches the empty key. Changing a filter resets the page. Clearing filters keeps the chosen sort order.

## Separate registration state from transport health

Identify targets by `EventSubscriptionId` (not display names), and read registration state and topic runtime state separately:

| Observation | Meaning |
| --- | --- |
| `Active` / `Inactive` / `Held` / `Disabled` registration | Host handler admission state. `Active` does **not** prove external transport health; `Held` allows local test delivery without transport activation; `Disabled` allows neither. |
| `Healthy` / `Subscribing` / `Recovering` / `Blocked` / `Failed` / `Stopped` topic | External provider status joined by exact `(nullable ServiceKey, TopicName)`. Reactivating a registration does **not** restart a `Failed` consumer loop. |
| No topic snapshot | Normal for local buses; for distributed buses it means unreported, **not** healthy. |
| `ProcessedMessages` / last errors | Process-local sampled counters (last 10 errors survive recovery to `Healthy` and do not prove current failure). |

Groups gate readiness independently. Each distributed subscription contributes its own current transport state to the passive resource view. A shared topic can have a healthy owner and a failed owner at the same time. Match handler errors by `InstanceId` to the subscription ID. Removing a subscription removes its resource. Topics show the least healthy owner's `StateMessage`. Recovery counts track transitions into `Recovering` (automatic retry). For `Blocked`, inspect the partition and offset, repair and restart the consumer. Other partitions can continue. A Kafka consumer cleanup failure prevents reuse of that topic, owner and receiver group until the host restarts. The topic retains the restart reason even if the affected registration is removed. Other groups remain independent.

Kafka awaits assignment. One connection warning need not invalidate membership. After total disconnection, reassignment, owned records, confirmed commits or bounded idle reads of committed offsets can restore readiness. Empty polls cannot. Blocked partitions and unconfirmed commit failures prevent readiness.

For Kafka, inspect topic runtime counters on each consuming host. Skipped and dead-lettered counts accumulate only after the source checkpoint is confirmed. The latter also requires the dead-letter handoff to succeed. Pending commits show the current outstanding work across active consumers. A departing consumer removes its pending contribution, so a decrease alone cannot prove a commit. Check the current state message for commit retries and the handler or Inbox for business completion.

Provider `ServiceKey` comparisons are ordinal and case-sensitive (`null` default key differs from a literal `"default"` key).

## Route publication vs local test delivery

- **Publish runtime payload (`EventBusTestService.PublishRuntimePayloadAsync`):** sends through the selected transport and **bypasses `[Outbox]` staging**. Distributed success confirms transport acceptance only.
- **Deliver locally to one handler (`PrepareLocalTestMessage` + `DeliverLocalTestMessageAsync`):** invokes `IEventReceiveDispatcher.DispatchTestAsync` for one `Active` or `Held` subscription through the real transaction and Inbox pipeline without publishing to a broker, advancing offsets, or activating a `Held` subscription. Explicit Replay reuses the original message ID so `[Inbox]` deduplication can be verified.
- **Row listeners** require an `Automatic` subscription and retain up to `TestListenerMessageLimit` (default 20) in-memory messages. They remain active when the dialog closes.
- **Standalone publishing** uses `PublishStandaloneMessageAsync(message, topic, ct)`. Match the returned `MessageId` with a receipt to verify delivery. Publishing requires no listener lease.
- **Standalone listeners** retain up to 100 messages on the default bus. Acquire an exclusive lease with `await using var lease = await testService.AcquireStandaloneListenerLeaseAsync(viewLifetimeToken)`. Check `lease.Snapshot` before calling `lease.SubscribeAsync(topic)`. Await `lease.UnsubscribeAsync()` before releasing control. If removal fails, the next lease in this scope adopts the same subscription and can retry removal.

## Programmatic change feeds

Inject singleton `EventBusMonitorService` and open a component-owned feed (never dispose the singleton):

```csharp
using var feed = monitor.OpenChangeFeed(viewLifetimeToken);
await foreach (var change in feed.Reader.ReadAllAsync(viewLifetimeToken))
{
    // Refresh current snapshots; treat payloads as read-only.
}
```

Each feed buffers up to 256 unread notifications; overflow drops oldest entries and increments `DroppedChangeCount`, signaling that a full snapshot refresh is required.
