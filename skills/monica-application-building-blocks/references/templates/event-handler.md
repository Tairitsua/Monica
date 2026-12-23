# EventBus consumers

## When to use

Choose a handler when the reaction is part of processing one [event delivery](domain-event.md). Implement `IDistributedEventHandler<TEvent>` for single distributed deliveries, `IDistributedBatchEventHandler<TEvent>` for groups, or `ILocalEventHandler<TEvent>` for an in-process reaction. For same-transaction rules, use the [commit decision](../scenarios/composition-by-semantics.md#what-must-commit-together) instead.

## Placement and naming

Put `DistributedEventHandler{Purpose}` or `LocalEventHandler{Purpose}` in the owning role's `EventHandlers/`. Keep that distributed prefix for batch handlers. Include the handler assembly in discovery. `AddEventBus()` registers the concrete handler and its delivery contracts as transients. Use the role, core and published language for `$ApplicationNamespace$`, `$DomainNamespace$` and `$ContractNamespace$` respectively. Resolve [metadata](../model/metadata-and-requirements.md) on each handler, including those marked `[Inbox]`.

## Minimal implementation

Choose one branch for each consumer. Declare collaborators on the concrete handler, including `ILogger<THandler>` only when the handler logs. The first and third examples use the same approval fact and delegate different business operations to domain services.

## Distributed Handler Example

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
public sealed class DistributedEventHandlerOrderApproved(DomainServiceNotifyWarehouse domainService)
    : IDistributedEventHandler<EventOrderApproved>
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
public sealed class DistributedEventHandlerRecordNotices(IRepositoryNotice repository)
    : IDistributedBatchEventHandler<EventOrderNotice>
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

## Local Handler Example

For local events sent through a shared Outbox, check [pending deliveries](../../../monica-infra-persistence/references/transactional-events.md#changing-local-handlers) when adding, removing or renaming a handler or moving it across assemblies.

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.EventBus.Abstractions.Handlers;
using $ContractNamespace$.Events;
using $DomainNamespace$.DomainServices;

namespace $ApplicationNamespace$.EventHandlers;

[BuildingBlockMetadata(
    "Refresh Order Read Model",
    Description = "Refreshes the local read model after order approval.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class LocalEventHandlerOrderApproved(DomainServiceRefreshReadModel domainService)
    : ILocalEventHandler<EventOrderApproved>
{
    public async Task HandleEventAsync(
        EventOrderApproved eventData,
        CancellationToken cancellationToken)
    {
        await domainService.ExecuteAsync(eventData.OrderId, cancellationToken);
    }
}
```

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
