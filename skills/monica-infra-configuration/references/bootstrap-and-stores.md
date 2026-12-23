# Startup inputs and Managed write targets

Use frozen Startup options for host construction. Managed definitions have one physical write target each.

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

`MonicaConfigurationInputPlan.Create` declares store and provider ownership. For a store-backed host with a managed JSON section:

```csharp
using Monica.Configuration.Bootstrap;

var plan = MonicaConfigurationInputPlan.Create(inputs => inputs
    .UseFileConfigurationStore(options => options.RootDirectory = "configuration-store")
    .AddManagedJsonFile("settings/operational.json", configure: file =>
    {
        file.SourceKey = "operational";
        file.SectionPaths = ["Operations"];
    }));

builder.AddMonica(monica => monica.AddConfiguration(plan));
```

Unmapped Managed definitions belong to the Store. Map file ownership by `DefinitionKeys` or `SectionPaths` (including descendants); each definition has one target. JSON providers follow Monica's value provider in declaration order. The host configuration chain determines effective precedence.

Saving a managed section rewrites the entire file as indented JSON. Other sections keep their values, but comments and formatting are lost. Keep hand-maintained notes in a separate input.

`SourceKey` is a stable logical identity. The default is the normalized relative path, or the file name for an absolute path; specify a key explicitly when deployments use different mount locations. `optional` and `reloadOnChange` default to true.

### JSON-only composition

To keep business values in a mounted JSON file without a database, use:

```csharp
var plan = MonicaConfigurationInputPlan.Create(inputs => inputs
    .AddManagedJsonFile("settings/managed.json")
    .UseManagedJsonMetadataDirectory("settings/.monica-config"));

builder.AddMonica(monica => monica.AddConfiguration(plan));
```

A single file without an explicit store owns the Managed definitions. Multiple files in a JSON-only plan require ownership mappings. A lightweight File Store holds definition metadata, publication history, audit groups, and optional configuration snapshots. Its default directory is `.monica-config/` under the host content root. The mounted files hold business values.

Ordinary appsettings files, environment variables, command-line values, and deployment files remain read-only providers. A higher-priority provider can shadow a Managed target. Editing that target does not copy the override into storage.

### File and database stores

- `UseFileConfigurationStore` persists the metadata, value, and audit state under `RootDirectory` using atomic file replacement.
- `UseDbConfigurationStore(db => ...)` from `Monica.Configuration.EfCore` registers `ConfigurationDbContext` with Repository. Skip a separate `AddDbContext<ConfigurationDbContext>` call. Configure the provider and connection using frozen Startup inputs. The host must apply migrations before accessing the store. A design-time factory that constructs the context directly supplies EF options and the native application scope’s `IServiceProvider`. Use the common [infrastructure table layout and migration-history policy](../../monica-infra-persistence/references/infrastructure-table-layout.md) in runtime and design-time configuration.
- `AddManagedSeedJsonFile(path)` optionally provides the initial Store document for missing definitions in Automatic mode. It is a provisioning input, outside the runtime provider chain. Existing documents are reused.

### EF Core schema

The configuration store owns eight tables. Required non-key strings have an empty string default. Preserve SQL `NULL` for absent optional fields when provisioning or importing records.

| Table | Purpose |
| --- | --- |
| `ConfigurationDefinitions` | Canonical definition metadata and revision |
| `ConfigurationDefinitionPublishers` | Current publisher observations |
| `ConfigurationDefinitionPublishHistories` | Definition revisions, previous/new schemas, and change summaries |
| `ConfigurationEffectiveValues` | Raw Store documents and optimistic versions |
| `ConfigurationMutationGroups` | Committed audit groups |
| `ConfigurationValueHistories` | Changed raw paths with stable target keys |
| `ConfigurationSnapshots` | Store-assigned snapshot IDs and capture metadata |
| `ConfigurationSnapshotDocuments` | Nullable restorable target JSON per captured definition |

Store keys use a shared case-insensitive definition identity with a normalized maximum length of 256 characters. EF uses concurrency tokens for `DefinitionRevision` and effective-value `Version`. One database transaction commits the value history and mutation group with the changed documents. See [runtime changes](runtime-changes.md) for expected versions and separate physical commit boundaries.

## Manual hosts

Set `monica.ConfigureApplication(options => options.AutonomousWork = false)` for Manual operation. Missing local documents use validated temporary values (`IsUnpersisted`); explicit edits remain available. See [Manual mode](runtime-changes.md#definition-publication-and-manual-managed-values) for lifecycle rules.
