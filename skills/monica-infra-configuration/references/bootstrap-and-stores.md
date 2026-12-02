# Startup inputs and managed stores

Use frozen Startup options for host-construction inputs (connections, providers, topology) and managed input plans for store-backed runtime settings.

## Deployment-owned startup options

Annotate deployment-owned options with `[Configuration("Section", Kind = ConfigurationKind.Startup)]`. Supply standard host configuration before `AddMonica`; Core captures one immutable provider snapshot before invoking its callback. Read the validated frozen instance with `GetStartupOptions<T>()` from `Monica.Configuration.Bootstrap`:

```csharp
using Monica.Configuration.Annotations;
using Monica.Configuration.Bootstrap;
using Monica.Configuration.Models;

builder.AddMonica(monica =>
{
    var resources = monica.GetStartupOptions<OptionsResources>();
    monica.AddConfiguration();
    // Compose resource providers from the validated frozen object.
});

[Configuration("Deployment:Resources", Kind = ConfigurationKind.Startup)]
public sealed class OptionsResources
{
    public bool RedisEnabled { get; set; }
    public string? RedisConnection { get; set; }
}
```

Key Startup constraints:
- The first host-wide read binds and validates immediately (discovered host-wide Startup owners validate even without an explicit read). Invalid host-wide inputs always fail startup, regardless of managed `RuntimeValidationBehavior`.
- Default-name `IOptions<T>`, `IOptionsSnapshot<T>`, and `IOptionsMonitor<T>` all return the same frozen object. Treat it as read-only; named options, `Configure`/`PostConfigure`, custom options validators, and monitor reload callbacks are unsupported for Startup owners.
- `Application:EnvironmentFiles` selects host-owned JSON deployment files (see [host composition](../../monica-infra-hosting/references/host-composition.md)). Deployment files are read-only for managed mutations and cannot own Managed sections; reloading them updates only the visible deployment candidate until restart.
- A Startup-only `AddConfiguration()` host requires **no** managed store; `ConfigurationReloadStatusReport.EffectiveValueStore` is `null` when no local Managed owners exist.

## Managed input plans and stores

`MonicaConfigurationInputPlan.Create` declares one store composition, an optional section-path convention, and ordered managed JSON files without performing store I/O. Pass the plan to `AddConfiguration(plan)`:

```csharp
var plan = MonicaConfigurationInputPlan.Create(inputs => inputs
    .UseFileConfigurationStore(options => options.RootDirectory = "configuration-store")
    .AddManagedJsonFile("appsettings.Managed.json", optional: true));

builder.AddMonica(monica => monica.AddConfiguration(plan));
```

- **Managed JSON files:** `AddManagedJsonFile` resolves from the content root (defaults: `optional: true`, `reloadOnChange: true`) and applies after the managed effective-value provider in declaration order. Avoid duplicating the same file path.
- **One-time provisioning:** `AddManagedSeedJsonFile(path)` seeds a missing managed document once in Automatic mode without entering the runtime provider stack (existing documents win; Manual hosts ignore it).
- **File store:** stores identity-addressed files under `RootDirectory` and retains the newest 200 publication revisions per definition.
- **EF Core store:** reference `Monica.Configuration.EfCore` and call `UseDbConfigurationStore(db => ...)` inside the plan using validated Startup connection inputs. The host owns `ConfigurationDbContext` migrations. For schema placement, apply `UseMonicaTableLayout` and `UseMonicaMigrationHistory` from the [common infrastructure table layout](../../monica-infra-persistence/references/infrastructure-table-layout.md) in both the runtime callback and design-time factory.
- **Automatic first seed:** in Automatic mode, a missing managed document is seeded from declared defaults and current sources under the configured [runtime validation policy](options-and-validation.md). Existing documents are never rewritten as startup repair.

## Manual hosts and shared environments

Set `monica.ConfigureApplication(options => options.AutonomousWork = false)` for a local host that must not publish metadata, create missing effective documents, or migrate shared stores.

- Missing documents for locally discovered Managed owners use a temporary, **completely validated** local fallback (`IsUnpersisted = true`, no stored version). Even under `DiagnosticOnly`, an invalid or unvalidated temporary fallback is fatal.
- File and EF Core reads in Manual mode perform no directory creation, table creation, or interrupted-delete repair. External JSON sources are reported read-only; see [Manual managed values](runtime-changes.md#manual-managed-values) for guarded edits.
- **Startup latency diagnostics:** measure `monica.configuration.startup.stage.duration` (milliseconds, `stage` and `result` tags) from meter `Monica.Configuration`. Attach the listener before `UseMonica()` to capture web activation measurements.
