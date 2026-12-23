# Inspect Repository contexts and database evidence

Register the [application's context and provider](repositories.md) through `AddRepository().AddDbContext<TContext>(configure)`. In the same web host reference `Monica.Repository.UI` and call `monica.AddRepositoryUI()` inside `AddMonica`. Only Repository registrations appear here. The module requires Repository, module-local localization and Console. Use `AddUIShell()` for the default Shell.

Use `Monica.Repository.UI.Pages` for host links. `RepositoryDashboardPage.PAGE_URL` opens the overview. `RepositoryActivityPage.PAGE_URL` and `RepositoryMigrationsPage.PAGE_URL` lead directly to the corresponding evidence for authorized operators.

Grant `Repository.View` for connection, activity and migration evidence. Treat revealed connection strings and captured SQL as sensitive. The scoped `RepositoryDiagnosticsFacade` requires `Repository.Migrate` to apply migrations. Configure host access with `$monica-infra-ui` → `references/shell-and-access.md`.

## Inspect an explicitly selected entity design model

Use `Monica.EntityFrameworkCore.EntityModelInspector` when tooling needs bounded, portable model evidence. The caller selects and safely creates the context; the inspector receives its design model and performs no database query, migration or host startup:

```csharp
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Monica.EntityFrameworkCore;

var snapshot = EntityModelInspector.Inspect(
    context.GetService<IDesignTimeModel>().Model,
    typeof(Order),
    context.GetType().FullName!,
    context.Database.ProviderName!);
```

The `monica-entity-model/v1` export includes the selected CLR entity and its owned dependents, inherited table mappings, property/column names, store types, nullability, shadow properties, concurrency tokens, length/precision, generation, SQL defaults/computed expressions, indexes and foreign keys. A single entity can span several tables. Runtime/compiled models can omit design metadata, so pass `IDesignTimeModel.Model`. Missing entities fail explicitly. Serialize the snapshot with the application's normal JSON options; a consumer such as Workflow must retain context/provider and source-revision provenance. The export describes the supplied model, never whether a deployed database matches it. Do not execute arbitrary application contexts merely for discovery.

## Navigate by the exact context identity

| Route | Use |
| --- | --- |
| `/repository-dashboard` | Compare registrations, physical targets, configured limits and options. Use `inspectContext` to open a registration. |
| `/repository-dashboard/activity` | Inspect sampled sessions and provider SQL. |
| `/repository-dashboard/migrations` | Reconcile the assembly with database history before applying changes. |
| `/repository-dashboard/options` | Redirect to the options section on Overview. |

Use the assembly-qualified `RepositoryDbContextRegistration.ContextId` for `context` on Activity, Migrations and single-context options. The UI compares the decoded ID ordinally. Keep the entire ID opaque and preserve the host's base path.

```csharp
var url = "repository-dashboard/activity?context="
    + Uri.EscapeDataString(registration.ContextId);
```

The circuit retains registry and per-context activity captures separately. Check both timestamps and refresh before acting. A failed refresh may leave earlier evidence visible. Preserve UTC instants and database wall times as described in `$monica-ui-components` → `references/time-display.md`.

## Read provider activity

Inspect both `Result<T>` and its data. An unsupported provider, a failed query inside a successful result, a successful query with zero visible sessions and a filter with no matches have different meanings.

PostgreSQL and openGauss templates query `pg_stat_activity` across databases. Login privileges affect visibility. Results can include other clients and the diagnostics session itself.

- `Rows`, `SessionCount` and `TotalSessions` cover the entire provider sample. `DatabaseSessions` and state counts cover the selected database by case-insensitive name, falling back to the entire sample when the name is unavailable.
- Pool limits and the pooling switch come from connection settings. Database session counts cannot measure application pool occupancy.
- `Runtime` measures time since `query_start`, which can refer to an idle session's last query.
- `Waiting` is nullable and independent of state. PostgreSQL checks `wait_event_type = 'Lock'`, so false still allows other waits. openGauss uses its native field.

## Inspect and apply migrations

Compare `AllMigrations` in the selected assembly with `AppliedMigrations` from database history. `AppliedCurrentAssemblyMigrations` is their intersection. `ExternalAppliedMigrations` are already recorded IDs missing from this assembly. Never schedule them as pending. Check `HasError` and treat unreadable history or counts as unknown.

1. Review the exact registration and current inventory before approving. Bulk approval covers **all registered contexts**, regardless of filters or selection.
2. `ModuleRepositoryUIOption.AllowMigrationUpdateInProduction` defaults to `false`. This gate applies to the Production UI. Direct facade callers must enforce their own environment policy and satisfy access and database permissions.
3. Each visit rechecks pending work under a fresh `MigrationCommandTimeout` (60 minutes by default) and EF command timeout. `AttemptedMigrations` records the pre-command inventory. Bulk execution visits contexts sequentially. Earlier commits survive later failures, and providers can issue transaction-suppressed commands.
4. Check the command envelope and each applied, skipped or failed outcome separately from the subsequent refresh. Cancellation can leave committed changes and an incomplete or absent outcome list. Re-read history before retrying.
