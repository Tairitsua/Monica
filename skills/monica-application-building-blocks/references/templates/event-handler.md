# EventBus consumers

## When to use

Choose a handler when a role reacts to an [event delivery](domain-event.md). Use `IEventHandler<TEvent>` for a single delivery and `IBatchEventHandler<TEvent>` for a group. The host selects the provider. For same-transaction rules, use the [commit decision](../scenarios/composition-by-semantics.md#what-must-commit-together).

## Placement and naming

Put `EventHandler{Purpose}` in the owning role's `EventHandlers/`. Include the handler assembly in discovery. `AddEventBus()` registers the concrete handler and its delivery contracts as transients. Use the role, core and published language for `$ApplicationNamespace$`, `$DomainNamespace$` and `$ContractNamespace$` respectively. Resolve [metadata](../model/metadata-and-requirements.md) on each handler, including those marked `[Inbox]`.

## Minimal implementation

Choose one branch for each consumer. Declare collaborators on the concrete handler, including `ILogger<THandler>` only when the handler logs.

## Handler Example

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.EventBus.Abstractions.Handlers;
using $ContractNamespace$.Events;
using $DomainNamespace$.DomainServices;

namespace $ApplicationNamespace$.EventHandlers;

[BuildingBlockMetadata(
    "Notify Warehouse After Order Approval",
    Description = "Coordinates the warehouse reaction to an approved order.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class EventHandlerOrderApproved(DomainServiceNotifyWarehouse domainService)
    : IEventHandler<EventOrderApproved>
{
    public async Task HandleEventAsync(
        EventOrderApproved eventData,
        CancellationToken cancellationToken)
    {
        await domainService.ExecuteAsync(eventData.OrderId, cancellationToken);
    }
}
```

## Batch Handler Example

Use a batch only when the receiver benefits from combining work. This alternative assumes an application-owned notice contract, repository and context with `AddInbox<OrdersDbContext>()` and its schema configured. The operation commits the group; do not save per item.

```csharp
using Monica.Core.Execution;
using Monica.ApplicationModel.Annotations;
using Monica.Repository.Inbox.Annotations;
using Monica.EventBus.Abstractions.Handlers;

[BuildingBlockMetadata("Record Order Notices", Description = "Stores new notices and their Inbox receipts in one transaction.")]
[Inbox("orders.record-notices.v1")]
public sealed class EventHandlerRecordNotices(IRepositoryNotice repository)
    : IBatchEventHandler<EventOrderNotice>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = new[] { typeof(OrdersDbContext) })]
    public Task HandleBatchAsync(IReadOnlyList<EventOrderNotice> events, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        repository.AddRange(events.Select(item => new Notice(item.OrderId, item.Text)));
        return Task.CompletedTask;
    }
}
```

## Changes to existing handlers

Before renaming or moving a handler, check its discovery assembly, role, transport key, topic, consumer group and stable Inbox consumer name. Drain pending in-process messages before changing the set of handlers that should receive them. Changing the consumer name or group can replay work. Verify idempotency before rolling it out.

## Common mistakes

- Do not rely on a local handler to see uncommitted state. Ordinary local publication waits, but the handler has its own scope.
- Honor cancellation in every dependency. Preserve deduplication identity across attempts; a timeout does not stop code that ignores cancellation.
- Keep work tied to a delivery here. Use a [job](job.md) for independently scheduled or operator-controlled runs, not as an extra retry layer.

## Related infrastructure

| Need | Read |
| --- | --- |
| Staging, before-commit effects and receive deduplication | `$monica-infra-persistence` → `references/transactional-events.md` |
| Event delivery and subscriptions | `$monica-infra-messaging` → `references/event-bus.md` |
| Explicit batch consumers | `$monica-infra-messaging` → `references/event-bus.md#explicit-batch-consumers` |
| Held subscriptions and targeted tests | `$monica-infra-messaging` → `references/event-bus.md#manual-delivery-and-held-subscriptions` |
| Handler activation | `$monica-infra-hosting` → `references/dependency-injection.md` |
