# UnitOfWork transactions

Monica's automatic UnitOfWork owns saving and commit for an operation. Register `RepositoryDbContext<TContext>` in `DbContextProviderType.UnitOfWork` mode (see [repositories](repositories.md), which requires `ModuleUnitOfWork`) and resolve handlers, repositories, and contexts from the operation's DI scope.

## Ordinary writes and adapter defaults

An ordinary command handler needs no transaction attribute. Stage writes via `IRepository<TEntity>.Add` / `Remove`; UnitOfWork begins a relational transaction, drains same-scope domain events, flushes participants, and commits on normal return:

```csharp
using Monica.Core.Mediator;
using Monica.Core.Results;
using Monica.Repository.Persistence.Abstractions;

public sealed record CommandSaveOrder(Order Order) : IRequest<Result>;

public sealed class CommandHandlerSaveOrder(IRepository<Order> orders)
    : IRequestHandler<CommandSaveOrder, Result>
{
    public Task<Result> Handle(CommandSaveOrder request, CancellationToken cancellationToken)
    {
        orders.Add(request.Order);
        return Task.FromResult(Result.Success());
    }
}
```

| Entry point | Default transaction mode |
| --- | --- |
| Mediator handler | `IQueryRequest` → `None`; commands and unclassified requests → `Automatic` |
| MVC action | `None` for `GET`, `HEAD`, `OPTIONS`; `Automatic` for other verbs |
| EventBus handler / Seeder / Hosted-service work item | `Automatic` |
| JobScheduler job / Hosted-service start-stop lifecycle | `None` |

## Business outcomes and explicit abort

Business failure and transaction rollback are strictly separate decisions across commands, queries, MVC actions, and nested calls:
- **Returned failures commit:** returning a failed `Result` / `Result<T>`, custom envelope, or HTTP error status is normal completion and **commits** staged/flushed writes.
- **Caught exceptions do not mark rollback:** catching an exception from a nested Shared call or handler never secretly marks the shared transaction.
- **Escaping exceptions roll back:** an exception escaping the outermost owning operation triggers automatic rollback and rethrows unchanged.
- **Explicit abort:** call `IUnitOfWorkManager.Current.Abort(...)` or `IExecutionTransaction.Abort(...)` when a business failure must invalidate the operation. `Abort(...)` records the first cause and immediately throws `TransactionRollbackOnlyException` (catching it cannot clear the abort or permit further Shared work/flushing/commit):

```csharp
var child = await inventoryApi.ReserveStock(request, cancellationToken);
if (child.IsFailure())
{
    unitOfWork.Current!.Abort(ExecutionTransactionFailure.FromResult("RequiredReservation", child));
}
return child;
```

Continuing after a failed Shared child does **not** roll back that child's writes (Monica does not create nested savepoints). When refactoring an independent child into a `Shared` participant, verify whether it previously relied on rolling back partial writes while returning a handled failure to its caller. Validate before writing when possible, or abort explicitly and translate `TransactionRollbackOnlyException` outside the owning transaction boundary.

Rolling back a transaction also undoes any failure status, `RetryCount` or error text staged inside that transaction. Persist retry or failure metadata either by leaving an earlier committed `Pending` row intact or through a short separate update after rollback completes.

## Domain defaults and shared connections

Under `AddApplicationModel()`, map each persisted domain to its primary `DbContext` (must belong to the domain core assembly):

```csharp
monica.AddUnitOfWork(options =>
{
    options.ForDomain(ProductDomain.Ordering, typeof(OrderingDbContext));
    options.ForDomain(ProductDomain.Inventory, typeof(InventoryDbContext));
});
```

Start with one relational database unless isolation or scale requires separation. Atomic multi-context participation requires one **scoped `DbConnection` instance** and one provider (never a singleton connection; separate connections require `ApiTransaction.Independent`, with no distributed commit):

```csharp
builder.Services.AddScoped(_ => new Microsoft.Data.Sqlite.SqliteConnection(connectionString));
builder.AddMonica(monica =>
{
    monica.AddRepository()
        .AddRepositoryDbContext<OrdersDbContext>((sp, db) =>
            db.UseSqlite(sp.GetRequiredService<Microsoft.Data.Sqlite.SqliteConnection>()))
        .AddRepositoryDbContext<InventoryDbContext>((sp, db) =>
            db.UseSqlite(sp.GetRequiredService<Microsoft.Data.Sqlite.SqliteConnection>()));
});
```

Precedence: explicit `UnitOfWorkScopeOptions` > method `[ExecutionTransaction]` > domain defaults.

## Shared and independent API calls

Generated APIs default to `ApiTransaction.Shared`. `Shared` is a **participation policy**, not automatic grouping: joining one physical transaction requires local execution, an active enclosing writable UnitOfWork owner, a compatible scoped `DbConnection` and provider, registered participating contexts, and compatible isolation requirements (a nested call cannot upgrade an active transaction's `IsolationLevel`). Without an enclosing UnitOfWork, sequential `Shared` calls commit separately. Opt into an independently committed boundary at the call site via `WithTransaction(ApiTransaction.Independent)` (returns a lightweight immutable view borrowing the client's scope):

```csharp
using Monica.ApplicationModel.Models;

var result = await inventoryApi
    .WithTransaction(ApiTransaction.Independent)
    .ReserveStock(request, cancellationToken);
```

| Scenario | `Shared` (default) | `Independent` |
| --- | --- | --- |
| No active unit of work (e.g., inside a JobScheduler job) | Resolves a fresh scope at the local target so sequential commands commit separately | Executes an independent root |
| Active transaction + compatible local target | Joins the physical transaction; outermost owner commits | Resolves a fresh scope/contexts and commits independently |
| Read-only root + writable child | Rejects before the child executes | Child owns a writable transaction and commits independently |
| Active transaction + different connection or remote target | Rejects before execution/HTTP (never falls back to Independent) | Executes and commits independently |
| Child explicitly aborts | Throws immediately; shared operation cannot commit | Child rolls back; parent may handle failure and continue |
| Child succeeds, parent later rolls back | Rolls back both | Committed child changes remain |

`ExecutionTransactionMode.None` never suspends an enclosing transaction and cannot substitute for `Independent`. On the same database, avoid letting an `Independent` child block on row locks held by its awaiting parent.

## Query contracts and failure propagation

Declare application requests with `IQuery<TData>` / `IQuery` or `ICommand<TData>` / `ICommand` (or custom `IRequest<TResult>` with `IQueryRequest` / `ICommandRequest`; never both). Generated endpoints require intent matching the Query/Command prefix.

Ordinary queries default to `None` (no root transaction); Shared queries join an active caller to read flushed, uncommitted data. A Query with an explicit consistency transaction or a manual root with `UnitOfWorkScopeOptions(IsReadOnly: true)` establishes an immutable **read-only root**; a Command cannot declare this feature. `IUnitOfWork.IsReadOnly` reports the root capability. Nested read-only participants inherit it, including writability inside a writable root. Nested writable `RunAsync` (including null options) and Shared commands cannot join a read-only root.

- Allows database and snapshot reads, ordinary non-`[Outbox]` events, and `Independent` calls. A healthy read-only root commits without draining or flushing.
- Rejects `SaveChanges` / `SaveChangesAsync` (even when empty), `FlushAsync`, `ExecuteSnapshotWriteAsync`, non-empty `IBulkWriter`, domain events, Outbox publication and Inbox handling with `InvalidOperationException` before effects. Use a Command, writable options or an independent transaction, or remove the write. A caught rejection neither faults the context nor requests rollback.
- Caller responsibility: no raw `ExecuteSqlRaw` / `ExecuteUpdateAsync` writes or in-memory staging/tracked mutations in read-only work. Monica does not classify SQL or guard every staging call. Queries without a managed transaction also depend on caller discipline.

Queries keep the same [explicit-abort contract](#business-outcomes-and-explicit-abort).

## Overrides and explicit participants

Apply `[ExecutionTransaction]` (`Monica.Core.Execution`) on the **concrete execution method** (never on request types or classes):

```csharp
[ExecutionTransaction(
    ExecutionTransactionMode.Automatic,
    DbContextTypes = new[] { typeof(OrdersDbContext), typeof(OrderProjectionDbContext) },
    IsolationLevel = System.Data.IsolationLevel.Serializable)]
public Task<Result> Handle(ApproveOrder request, CancellationToken cancellationToken)
```

- `None` skips the automatic outer UnitOfWork (useful for cache/external-only commands or partial-success orchestrators calling `Independent` children); `None` rejects `IsolationLevel` and nonempty `DbContextTypes`.
- Nested calls cannot upgrade an active transaction's `IsolationLevel`; set required isolation on the root or use `Independent`.
- The first entry in `DbContextTypes` owns the physical transaction and Inbox/Outbox rows; additional contexts must share the same `DbConnection`.

For code outside an execution adapter, resolve `IUnitOfWorkManager` and repositories from the same DI scope and call `unitOfWork.RunAsync(..., options, cancellationToken)`. Managers are single-use; retry in a fresh DI scope. During active writable work, `Current.FlushAsync()` and `SaveChangesAsync()` flush without committing.

## First-failure diagnostics

`IUnitOfWork.FirstFailure` and `IExecutionTransaction.FirstFailure` stay `null` for returned failures and handled exceptions, capturing only the first explicit `Abort(...)` or escaping owner exception (`ExecutionTransactionFailure.FromResult` / `FromException`, without request payloads, credentials, or SQL text). Subsequent aborts never overwrite `FirstFailure`. `TransactionRollbackOnlyException` carries that first cause and pairs with [exception diagnostics](../../monica-infra-execution/references/exception-diagnostics.md).

## Save ownership and database commands

UnitOfWork is the sole transaction owner for transactional Outbox capture. Inside a verified managed physical transaction, `RepositoryDbContext` disables EF automatic savepoints during save (restoring the setting afterward) and faults the context on any failed save so incomplete business/Outbox capture cannot be silently reused even if caught.

- Once domain events drain, final flushing is reserved for the save pipeline: public flushes, nested work, transactional events and native business writes reject. Snapshot finalization permits participant access and `Abort(...)`, not managed writes. The scope is terminal before physical commit; commit callbacks cannot abort or start Shared work. Startup callbacks cannot save or reenter the operation; unmanaged saves before startup remain supported.
- Persistence policies, EF save callbacks, and entity-event projections must throw or call `Abort(...)` on failure; saves recheck abort after each flush. Rejections prioritize terminal state, then rollback-only, then writability and phase.
- Empty writable or unmanaged saves still execute policies/callbacks without issuing write commands when nothing is staged. Read-only saves are rejected before policies/callbacks, regardless of whether projections are enabled.
- Durable Outbox publishing and entity-event projections require a managed UnitOfWork; a manually started EF transaction alone does not enable them. See [transactional events](transactional-events.md).
