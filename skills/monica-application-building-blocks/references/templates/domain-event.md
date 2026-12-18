# EventBus facts

## When to use

Define a domain event when another building block needs a stable business fact or shared notification. If the effect **must** succeed in the original transaction, choose a [before-commit effect](../scenarios/composition-by-semantics.md#what-must-commit-together) instead. An EventBus payload does not establish that boundary.

## Placement and naming

Implement `Monica.EventBus.Events.IDomainEvent` on a class or record named `Event{Fact}`. The marker identifies the fact in the catalog. Choose delivery on the publisher and consumer. Put the contract in `Domains/{Domain}/Events/`; `$ContractNamespace$` is the published language, for example `Platform.Protocol.Domains.Ordering`. Put generic synchronization envelopes in the shared system language and business facts in their owning domain.

Use an unversioned CLR name initially. Add a suffix for an incompatible contract revision, not for relocation or a different delivery policy. Include both contract and [consumer](event-handler.md) assemblies in discovery. An open generic definition is not itself discovered; closed payloads used by discovered handlers can appear separately when the definition is in scope.

## Minimal implementation

Use the published language's existing constant container where available. Resolve [metadata placeholders](../model/metadata-and-requirements.md) for this concrete fact.

## Domain Event

```csharp
using Monica.EventBus.Annotations;
using Monica.EventBus.Events;
using Monica.ApplicationModel.Annotations;

namespace $ContractNamespace$.Events;

public static class Const
{
    public const string EventOrderApproved = "ordering.order-approved";
}

[EventName(Const.EventOrderApproved)]
[BuildingBlockMetadata(
    "Order Approved Event",
    Description = "Publishes the fact that an order was approved.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class EventOrderApproved : IDomainEvent
{
    public long OrderId { get; init; }
    public string Number { get; init; } = string.Empty;
}
```

## Common mistakes

- Describe what happened, not which handler should run. Send a small serializable payload, never a tracked graph. Use `DateTimeOffset` for instants and `DateTime` for wall-clock values.
- Define the transport name once and reference it directly from `[EventName]`. Check explicit topic overrides before renaming the CLR type; preserve deployed identities deliberately.
- Choose `[Outbox]` for reliable handoff independently of local versus distributed delivery. It does not replace the event contract or make a receiver idempotent.

## Related infrastructure

| Need | Read |
| --- | --- |
| Staging, before-commit effects and receive deduplication | `$monica-infra-persistence` → `references/transactional-events.md` |
| Event delivery and subscriptions | `$monica-infra-messaging` → `references/event-bus.md` |
