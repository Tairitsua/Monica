# Repository contexts and aggregate access

`ModuleRepository` supplies EF Core repository contexts and `IRepository<TEntity>`. The application owns its entities, EF model, database provider, connection settings, and migrations. A key-value cache or shared service registry belongs to the hosting skill's state stores (`$monica-infra-coordination` → `references/state-stores.md`).

Project the fields you need with LINQ `Select` before materialization. For example, `orders.Select(order => new { order.Id, order.Number })` leaves large payload columns out of the query. Use `Page<T>` for application pages with an optional `int` total. If the contract needs a 64-bit count, keep it in the application result type.

Pass the owning scope's native `IServiceProvider` to `RepositoryDbContext<TContext>`. The protected `Services` property is for optional infrastructure in derived contexts. Inject dependencies such as snapshot readers into repositories directly. The default audit setter is scoped. A context created by the repository factory owns its own scope and must be disposed by its caller.

## Register the application context

For the context and narrow repository class shapes, use the application repository template in `$monica-application-building-blocks` (`references/templates/repository.md`). In this example, `OrdersDbContext` is that application-owned context and `connectionString` selects its database. Register it inside the host's `AddMonica` callback:

```csharp
using Microsoft.EntityFrameworkCore;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

builder.AddMonica(monica =>
{
    monica.AddRepository()
        .AddDbContext<OrdersDbContext>(db => db.UseSqlite(connectionString));
});
```

`OrdersDbContext` derives from `RepositoryDbContext<OrdersDbContext>`. Call `AddDbContext` on the **Repository registration** to include repositories, a scoped provider and `IDbContextFactory<T>`. Use `(sp, db) => ...` for scoped dependencies. Dispose factory-created contexts, each of which owns a new scope.

`DbContextProviderType.UnitOfWork` is the default and adds UnitOfWork automatically. A domain's sole participating context needs no `ForDomain` mapping. For joint writes use [one shared connection](transactions.md#domain-defaults-and-shared-connections). Use `DbContextProviderType.Default` for independent or explicitly selected stores. Apply migrations before the first write.

Expose each aggregate as a public instance `DbSet<TEntity>`. For `IEntity` sets Monica registers transient `IRepository<TEntity>` and `IEfEntityStore<TEntity>` services against the scoped context. `IEntity<TKey>` also supplies both keyed contracts. Existing registrations take priority. Navigation-only entities receive no automatic repository.

`AddRepository()` discovers non-generic implementations of `IRepository<TEntity>` within the host assembly scope. The concrete type and domain repository interfaces get separate scoped descriptors, preserving earlier explicit registrations. They share the scoped context. Register an in-memory service that implements an independent business interface directly on `IServiceCollection`.

The core `IRepository<TEntity>` stages `Add`/`AddRange` and `Remove`/`RemoveRange`; `IRepository<TEntity,TKey>` additionally loads a tracked aggregate by key. Range staging retains normal graph tracking, audit, deletion policies, and enabled entity projections; it does not select a native database bulk API. Domain-specific repositories add purposeful tracked queries. The repository interface deliberately has no `Save` method; [transactions](transactions.md) owns the commit. Registration supplies a local database boundary, not a distributed transaction or an EventBus transport. Add [transactional events](transactional-events.md) when outbox, inbox, or entity projections must join the commit.

`EfRepository` staging and tracked mutations do not check writability; callers must keep read-only work free of these changes. See the [root capability contract](transactions.md#query-contracts-and-failure-propagation).

Repository contexts use EF's standard options composition, including `ConfigureDbContext<TContext>` contributions. Contexts remain scoped and options are transient; options callbacks resolve scoped dependencies from the requesting scope. The owned factory creates a fresh scope and consumes the same options pipeline instead of constructing a separate options builder. Disposing a factory-created context also disposes that scope.

Use `monica.AddRepository().AddResourceQueries()` for EF Core ModelQuery translation and scoped `IResourceQueryExecutor<TEntity>` services. Define typed reads with `From` over a filtered query or a query factory. For runtime columns opt into `WithRequestedFields()` and use a factory so validation precedes repository work. Keep the repository scope alive through stream enumeration and pass the enumeration token to any asynchronous setup. See [resource operations](../../monica-infra-web/references/resource-operations.md) for paging, selected fields, and streaming.

## Apply entity conventions

Without a configured default, `string? RequestId` preserves `null` separately from `""`. Check how your database indexes nulls before using a unique idempotency key. Review migrations for removed string defaults and retain required ones with `HasDefaultValue(string.Empty)`.

Implement `IHasSoftDelete` on the hierarchy root. `db.Orders.IncludeSoftDeleted()` from `Monica.Repository.Persistence.Extensions` disables only `Monica.SoftDelete`. Name tenant and access filters separately. Calling `IgnoreQueryFilters()` without names disables all filters.

`FullAuditedEntity<TKey>` fills missing creation and deletion fields and updates modification fields on edits and soft deletes. Without a current user or an imported ID, the actor ID stays null unless the model supplies a default. When overriding `ApplyAudit`, check `CreatorId` before `base.ApplyAudit` to preserve imported ID and name pairs.

For partial auditing, implement the rule directly on the entity.

```csharp
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Models;

public sealed class Receipt : Entity<Guid>, IAuditedEntity
{
    public DateTime? EditedAt { get; private set; }

    public void ApplyAudit(PersistenceChangeKind kind, in AuditStamp stamp)
    {
        if (kind == PersistenceChangeKind.Updated) EditedAt = stamp.Time;
    }
}
```

Each save shares one stamp with deployment time (UTC by default) and nullable `UserId` and `UserName` from scoped `ICurrentUser`. `Deleted` means soft deletion. Physical deletes skip auditing. Restores use `Updated` and require explicit cleanup of deletion fields.

Change only local scalar fields. `IPersistencePolicy` runs after auditing and concurrency. `IHasCreationTime` controls default ordering and `IHasConcurrencyStamp` enables optimistic concurrency.

Implement `IHasExtraProperties` with `public ExtraPropertyDictionary ExtraProperties { get; set; } = [];`. Use `order.SetProperty("source", "import")` and `order.GetProperty<string>("source")`. Missing and null fields return the fallback. Check `ExtraProperties.ContainsKey` to distinguish them. Reloaded JSON uses Int64 for integers, Double for fractions, DateTime for ISO timestamps and JsonElement for objects and arrays.

## Assign application UUID keys

An application creates technical entity identities directly with `Guid.CreateVersion7()` before it adds or relates the objects. Standard `IEntity<Guid>.Id` primary keys are configured as `ValueGeneratedNever`. Configure any additional application-owned UUID key explicitly the same way. The tracked save pipeline and `IBulkWriter` reject `Guid.Empty` for these keys without changing the input. Loading, restoration, synchronization, and retry retain the supplied identity, including valid UUIDs from older versions.

Keep identity assignment consistent across creation, mapping, references and serialized contracts. Database-generated business counters and ordered store sequences have separate contracts.

## Configure a default detail graph

`EfRepository<TDbContext,TEntity>` exposes a no-tracking `Query` and a `Details` query that calls `ApplyDetails(Query)`. The default `ApplyDetails` returns its input unchanged. Override it on the concrete repository when an entity has a canonical eager-loading graph; `Order` and its `Lines` navigation here are application-owned types:

```csharp
public override IQueryable<Order> ApplyDetails(IQueryable<Order> query)
    => query.Include(order => order.Lines);
```

Use `repository.Details` when the operation needs the default graph. To add it to an existing query, call `IRepositoryDetailsConfigurator<TEntity>.ApplyDetails`. Use `Details.AsTracking()` or apply the configurator to an explicitly tracked query for mutation loading. Enumerate queries within the owning operation scope.

`IsShardingTable` defaults to `false`; a provider-specific concrete repository can override it for selected-field projections that require different sorting behavior. The native repository does not detect a sharding provider or change transaction ownership.

## Insert prepared rows through a native provider

`IBulkWriter` in `Monica.Repository.Bulk.Abstractions` creates explicit native insert operations. Rows need not implement `IEntity`. Keep the writer inside named infrastructure/repository operations; ordinary business consumers keep their narrow repository interface. The existing Repository package owns the abstraction and execution guard. Database-specific adapters and their dependencies belong to the consuming application's infrastructure or an independently selected extension; Monica does not add a provider project or select one automatically.

The host must first register its context, then select exactly one singleton `IBulkInsertProvider` implementation for it. In the host's `AddMonica` callback, `OrdersDbContext` and `ApplicationBulkInsertProvider` below are application-owned types:

```csharp
monica.AddRepository()
    .AddDbContext<OrdersDbContext>(ConfigureDatabase)
    .UseBulkInsert<OrdersDbContext, ApplicationBulkInsertProvider>();
```

Inside a named operation with an active writable managed UnitOfWork, resolve `IBulkWriter` and pass the actual participating physical context and prepared rows:

```csharp
await bulkWriter.Insert(context, rows)
    .WithAuditProperties()
    .ExecuteAsync(cancellationToken);
```

Omit `WithAuditProperties()` when rows already contain their final fields. It returns a new immutable operation and calls `IAuditedEntity.ApplyAudit` with `Created` before provider validation and I/O. All opted-in entities in that execution share the same stamp. The writer does not attach rows, traverse navigations, run persistence extensions, generate audit logs, publish events or apply optimistic concurrency or soft deletion. `Execute` is the synchronous counterpart.

Every nonempty insert requires an active writable managed transaction, validated before row validation or change detection. The writer borrows the supplied context and transaction, reports its row type to snapshot version tracking after row validation, and never saves or commits for the caller. Provider selection uses the context's owning scope and registered generic context type, including physical adapters. A logical sharding coordinator is rejected: select a physical route whose connection and transaction match its owner, then execute sequentially. Additional effects from triggers require the named operation's complete snapshot dependency declaration; the writer cannot infer them.

Empty input is a no-op after cancellation validation. Duplicate client-assigned primary keys, pending mutations of the same mapped type, and conflicts with tracked keys are rejected. The provider rejects unsupported database/mapping shapes before I/O. No failure falls back to EF staging. Audit and provider exceptions propagate without implicitly requesting rollback. A caller that catches one owns the decision to recover or explicitly abort; native writes completed before the exception remain eligible for commit. See [business outcomes and explicit abort](transactions.md#business-outcomes-and-explicit-abort).

Generated values are not hydrated into caller-owned rows. Allocate client keys before routing and follow the provider's rules for generated/default columns and value converters. Input collections and rows remain caller-owned and must not be mutated concurrently. The provider extension point must be safe across independent contexts, validate without I/O, and use the supplied connection and transaction without replacing, committing, saving, or attaching them.

Test the adapter against its actual provider. Verify that tracked changes, native inserts, snapshot revisions and Outbox writes roll back together when the operation aborts.

## Validate other native provider access

Provider APIs that bypass EF command interceptors, such as binary COPY, must call
`RepositoryDbContext<TContext>.ValidateDatabaseAccess()` immediately before database I/O. This reuses
the checks for failed saves, terminal or rollback-only operations, selected transaction participants,
and physical adapters sharing their transaction owner's connection and transaction. Validation
does not access the database, start or commit a transaction, or apply save policies. The technical
adapter still supplies provider prerequisites and propagates failures. A consumer that catches a provider
error must deliberately recover valid state or call `IUnitOfWorkManager.Current!.Abort(...)`; catching
alone does not request rollback or repair a damaged physical transaction. The shared `IBulkWriter`
already performs writable-access validation for its insert operations. `ValidateDatabaseAccess()` is not a
write authorization check and does not classify SQL; for controlled native writes use `ExecuteSnapshotWriteAsync`
or `IBulkWriter` in an active writable root, including when no dataset is registered.

## Inspect repository registrations

To inspect these registrations through `AddRepositoryUI()`, use [Repository diagnostics](repository-diagnostics.md) for the four task routes, exact context identity, provider activity scope, and migration command outcomes.
