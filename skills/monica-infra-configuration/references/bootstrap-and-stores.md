# Startup inputs and Managed configuration stores

Use frozen Startup options for host construction. A host owns its CLR definitions and persists Managed documents in one Store.

## Deployment-owned Startup options

Declare Startup ownership and an explicit section path before Monica captures the startup snapshot.

```csharp
using Monica.Configuration.Annotations;
using Monica.Configuration.Bootstrap;
using Monica.Configuration.Models;

builder.AddMonica(monica =>
{
    var resources = monica.GetStartupOptions<OptionsResources>();
    monica.AddConfiguration();
    // Compose providers using the frozen resources.
});

[Configuration("Deployment:Resources", Kind = ConfigurationKind.Startup)]
public sealed class OptionsResources
{
    public bool RedisEnabled { get; set; }
    public string? RedisConnection { get; set; }
}
```

Default-name `IOptions<T>`, `IOptionsSnapshot<T>`, and `IOptionsMonitor<T>` share the read-only frozen Startup object. No Managed store is required. After reload, the workbench compares deployment candidates (including `Application:EnvironmentFiles`) with frozen values. See [host composition](../../monica-infra-hosting/references/host-composition.md) and [role admission](options-and-validation.md).

## Managed input plans

Register the Store once. Other configuration providers remain inputs. A seed JSON file supplies initial values only.

```csharp
using Monica.Configuration.Bootstrap;

var plan = MonicaConfigurationInputPlan.Create(inputs => inputs
    .UseFileConfigurationStore(options => options.RootDirectory = "configuration-store")
    .AddManagedSeedJsonFile("settings/initial.json"));

builder.AddMonica(monica => monica.AddConfiguration(plan));
```

Use `DeclareManagedSettings<T>()` in the composition root for a module-owned definition that must be present even when the module is disabled. `SetCategory<T>()` classifies an existing definition. All hosts editing the same values must have compatible declarations. A Store contains no CLR metadata and cannot enable remote editing on its own.

### File and database stores

- `UseFileConfigurationStore` persists values, groups, history and snapshots under `RootDirectory` using atomic file replacement.
- `UseDbConfigurationStore(db => ...)` from `Monica.Configuration.EfCore` registers `ConfigurationDbContext` with Repository. Skip a separate `AddDbContext<ConfigurationDbContext>` call. Configure the provider and connection using frozen Startup inputs. The host must apply migrations before accessing the store. A design-time factory that constructs the context directly supplies EF options and the native application scope’s `IServiceProvider`. Use the common [infrastructure table layout and migration-history policy](../../monica-infra-persistence/references/infrastructure-table-layout.md) in runtime and design-time configuration.
- `AddManagedSeedJsonFile(path)` optionally provides the initial Store document for missing definitions in Automatic mode. It is a provisioning input, outside the runtime provider chain. Existing documents are reused.

### EF Core schema

The configuration store owns five tables. Required non-key strings have an empty string default. Preserve SQL `NULL` for absent optional fields when provisioning or importing records.

| Table | Purpose |
| --- | --- |
| `ConfigurationEffectiveValues` | Nullable raw documents and monotonically increasing versions |
| `ConfigurationMutationGroups` | Committed audit groups |
| `ConfigurationValueHistories` | Changed raw paths belonging to committed groups |
| `ConfigurationSnapshots` | Store-assigned snapshot IDs and capture metadata |
| `ConfigurationSnapshotDocuments` | Nullable restorable target JSON per captured definition |

Definition keys are case insensitive with a normalized maximum length of 256 characters. The effective document version protects writes. Removing a whole document retains its row with null JSON and increments the version. Subsequent starts skip that row during seeding. A group, its history, the changed values and an optional full snapshot commit together.

## Manual hosts

Set `monica.ConfigureApplication(options => options.AutonomousWork = false)` for Manual operation. Missing local documents use validated temporary values (`IsUnpersisted`). Explicit edits and manual refresh remain available.
