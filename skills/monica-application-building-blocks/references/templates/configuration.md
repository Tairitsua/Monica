# Application configuration

## When to use

Choose Startup for values needed to compose providers, connections or endpoints. They remain frozen until restart. Choose Managed (the default) for settings consumed after DI and maintained through a store, even when applying a particular change requires restart. The accessor does not choose ownership.

## Placement and naming

Use `Options{Purpose}.cs` in the consuming core, role or host's `Configurations/` folder, not Protocol. Reusable technical settings stay with their capability. Declare `[Configuration]` directly on each definition; native framework options keep their own names. Add applicable requirement evidence under the [metadata rules](../model/metadata-and-requirements.md).

## Minimal implementation

### Managed business settings

In `Domains.Ordering/Configurations/OptionsOrderProcessing.cs`, make the persisted identities explicit:

```csharp
using System.ComponentModel.DataAnnotations;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.ApplicationModel.Annotations;

namespace Domains.Ordering.Configurations;

[Configuration("Ordering:Processing", DefinitionKey = "ordering.processing",
    ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable)]
[BuildingBlockMetadata("Order processing settings",
    Description = "Controls order approval behavior and batch size.",
    Tags = ["ordering", "approval"])]
public sealed class OptionsOrderProcessing
{
    public bool AutoApproveEnabled { get; set; }

    [Range(1, 1000)]
    public int ApprovalBatchSize { get; set; } = 100;
}
```

Choose `IOptionsSnapshot<T>` for a scoped value or `IOptionsMonitor<T>` for a long-lived consumer that supports live changes. Declare the class default and any property overrides according to how consumers use the values. The BuildingBlocks catalog lists each distinct constructor accessor and the class default. An `IOptions<T>` consumer of a class declared `OnlineReloadable` merits a cache review. This diagnostic never changes the configuration contract or the [impact of a write](../../../monica-infra-configuration/references/runtime-changes.md#review-write-impact).

### Startup persistence settings

This domain's passive repository requires a connection whenever included. An optional integration should instead validate its prerequisites when selected.

```csharp
using System.ComponentModel.DataAnnotations;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.ApplicationModel.Annotations;

namespace Domains.Ordering.Configurations;

[Configuration("Ordering:Database", Kind = ConfigurationKind.Startup)]
[BuildingBlockMetadata("Ordering database connection",
    Description = "Selects the database used by Ordering persistence.",
    Tags = ["ordering", "persistence"])]
public sealed class OptionsOrderingDatabase
{
    [Required, OptionSetting(IsSensitive = true)]
    public string ConnectionString { get; set; } = "";
}
```

Read the frozen value with `context.GetStartupOptions<OptionsOrderingDatabase>()` in the domain's `ConfigurePassive(ApplicationRegistrationContext context)` using `Monica.Configuration.Bootstrap`. Supply its `ConnectionString` to the existing provider registration.

## Persisted configuration identity

A Managed definition has a section path and a definition key. To keep those identities stable across CLR type or namespace changes, declare both with `[Configuration("<section>", DefinitionKey = "<key>")]`. A deliberate key change requires a data migration. Stop writers, back up the values, check for target conflicts, and verify the migrated values before resuming writes.

When moving a setting to Startup, supply its effective value in the deployment inputs before switching its consumers. Stored Managed values and publication history have their own lifecycle.

## Common mistakes

- Do not read Managed values during composition or construct a temporary service provider. A monitor cannot turn frozen Startup settings into live ones.
- Do not introduce a forwarding domain service merely to read a setting. Consume it where the rule lives. Keep [deployment and local inputs](../../../monica-application/references/04-startup-and-local-execution.md) separate from the definition.

## Related infrastructure

| Need | Read |
| --- | --- |
| Binding, validation, accessors and sensitive values | `$monica-infra-configuration` → `references/options-and-validation.md` |
| Bootstrap and store ownership | `$monica-infra-configuration` → `references/bootstrap-and-stores.md` |
| Publication and reload | `$monica-infra-configuration` → `references/runtime-changes.md` |
