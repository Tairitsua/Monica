# Entities and aggregates

## When to use

Give identity and state transitions to the object that can enforce their invariants. Use a value object for a constrained concept without identity. A request, read projection or event is not a persistence entity.

## Placement and naming

Put `Order.cs` in the owning domain core's `Entities/` folder and `Entities` namespace. Use the business name and the project's adopted entity family. Keep EF mapping with the [repository and context](repository.md).

## Minimal implementation

This example uses an application-assigned UUID; `$DomainNamespace$` is the owning core, for example `Domains.Ordering`. Replace [metadata placeholders](../model/metadata-and-requirements.md) with real evidence.

```csharp
using Monica.ApplicationModel.Annotations;
using Monica.Repository.Entity.Abstractions;

namespace $DomainNamespace$.Entities;

[BuildingBlockMetadata(
    "Order",
    Description = "Owns order state transitions and invariants.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class Order : Entity<Guid>
{
    public string Number { get; private set; } = string.Empty;
    public bool IsApproved { get; private set; }

    public Order(Guid id, string number)
    {
        if (id == Guid.Empty) throw new ArgumentException("Order identity is required.", nameof(id));
        Id = id;
        Rename(number);
    }

    public void Rename(string number)
    {
        if (string.IsNullOrWhiteSpace(number))
        {
            throw new ArgumentException("Order number is required.", nameof(number));
        }

        Number = number.Trim();
    }

    public void Approve()
    {
        if (IsApproved)
        {
            throw new InvalidOperationException("Order is already approved.");
        }

        IsApproved = true;
    }
}
```

Create a new object with `new Order(Guid.CreateVersion7(), number)` and assign identities before wiring relationships. `Approve()` rejects a repeated transition; the caller cannot toggle the flag directly.

## Audit fields

Use `FullAuditedEntity<TKey>` for standard creation, modification and soft deletion. For a partial rule, implement `IAuditedEntity.ApplyAudit` on the entity. Read the supplied stamp. Choose whether to preserve imported values. Use `IHasCreationTime` only when exposing a creation time for query ordering.

## Common mistakes

- Preserve the existing identity on update, restore, import, synchronization and retry of the same accepted object. A genuinely new copy gets a new identity; a business number or revision is not a substitute.
- Do not regenerate keys based on UUID version, rely on the repository to fill empty UUIDs, or let a mapper overwrite the tracked key.
- A private setter does not prevent competing writers from loading the same state. Select an [aggregate concurrency strategy](../scenarios/aggregate-concurrency.md) when that matters.

## Related infrastructure

| Need | Read |
| --- | --- |
| Audit fields and soft deletion | `$monica-infra-persistence` → `references/repositories.md#apply-entity-conventions` |
| Application-owned entity keys | `$monica-infra-persistence` → `references/repositories.md#assign-application-uuid-keys` |
| Write boundaries | `$monica-infra-persistence` → `references/transactions.md` |
