# Configuration Template

Use a Configuration Building Block for actual configurable behavior. Name the application-authored type `Options{Purpose}` and its file `Options{Purpose}.cs`; Monica and Microsoft option types retain their native names. Keep options narrow and beside the consuming domain, role, reusable infrastructure capability or host. Protocol contains no configuration definitions.

## Select ownership before the accessor

- Use `ConfigurationKind.Startup` for values read during composition or selecting connections, providers, endpoints and process/site identity. Declare an explicit section path. Values come from standard host configuration and remain frozen until restart.
- Managed is the default for business settings consumed after DI. Its store and declared reload behavior control changes. A business setting can remain Managed even when applying a change requires restart.
- Runtime consumers use the appropriate `IOptions<T>`, `IOptionsSnapshot<T>` or `IOptionsMonitor<T>`. Those default-name interfaces all return the same frozen object for Startup; the accessor does not determine configuration ownership.
- Building Block diagnostics report Startup values as requiring restart even with snapshot/monitor consumers or no discovered consumer. Accessor-based reload inference applies only to Managed definitions.
- Composition reads only Startup options through `GetStartupOptions<T>()` on its Monica builder or registration context. Do not resolve options from a temporary service provider or use a managed store as startup authority.

Use the shared [startup and local execution contract](../../monica-application/references/04-startup-and-local-execution.md) for environment files and local profiles. The infrastructure [options reference](../../monica-infra-configuration/references/options-and-validation.md) owns binding, validation, sensitive values and reload semantics.

## Managed business settings

This example belongs in `Domains.Ordering/Configurations/OptionsOrderProcessing.cs` and uses stable explicit identities. Add only applicable actual requirement annotations under the [metadata rules](03-building-block-context-metadata.md).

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

An operation-scoped consumer can use `IOptionsSnapshot<OptionsOrderProcessing>` for a consistent value during its scope. A long-lived consumer that supports live changes uses `IOptionsMonitor<T>`; a fixed-value consumer uses `IOptions<T>` and requires restart for changes to reach that instance. Keep the definition's declared behavior compatible with its consumers. Reading a setting does not justify a forwarding DomainService by itself; consume it where the actual domain rule or orchestration lives.

## Startup persistence settings

The domain owns this connection setting because its passive repository needs it whenever included. An optional provider instead needs a valid unconfigured shape and checks its prerequisites when selected; do not make every possible connection globally required.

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

Inside the existing domain's `ConfigurePassive(ApplicationRegistrationContext context)`, use:

```csharp
using Monica.Configuration.Bootstrap;
using Domains.Ordering.Configurations;

var database = context.GetStartupOptions<OptionsOrderingDatabase>();
// Use database.ConnectionString in this domain's existing provider registration.
```

The host-wide value is validated immediately and shared with later default-name options injection. Consumers must treat it as read-only. Discovered host-wide Startup owners are validated even without an explicit read. A role-exclusive integration can opt into [role-scoped preflight](../../monica-infra-configuration/references/options-and-validation.md) and bind only where its owner is assigned. File reloads expose candidates for inspection. Keep current-process selection in `Application` and canonical AppId, AppName, scope and role placement in `Deployment.Applications` / `Deployment.Scope`.

## Persisted configuration identity

A Managed definition has a section path and a definition key. To keep those identities stable across CLR type or namespace changes, declare both with `[Configuration("<section>", DefinitionKey = "<key>")]`. A deliberate key change requires a data migration. Stop writers, back up the values, check for target conflicts, and verify the migrated values before resuming writes.

When moving a setting to Startup, supply its effective value in the deployment inputs before switching its consumers. Stored Managed values and publication history have their own lifecycle.
