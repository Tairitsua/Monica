# UnitOfWork transactions

Monica's automatic UnitOfWork owns saving and commit for an operation. Register `RepositoryDbContext<TContext>` in `DbContextProviderType.UnitOfWork` mode (see [repositories](repositories.md), which requires `ModuleUnitOfWork`) and resolve operations, repositories, and contexts from the operation's DI scope. The UnitOfWork and Repository modules register their own execution behaviors. Configure transaction mode and Inbox participation on the operation or handler.

## Ordinary writes and adapter defaults

An ordinary command needs no transaction attribute. Stage writes via `IRepository<TEntity>.Add` or `Remove`. UnitOfWork begins a relational transaction, drains same-scope domain events, flushes participants and commits on normal return.

```csharp
internal sealed class CommandHandlerCreateOrder(IRepository<Order> orders) : CommandHandler
{
    [PublicHttp(ApiHttpMethod.Post, "orders/create")]
    public Task<Result> CreateOrderAsync(CreateOrder request, CancellationToken cancellationToken)
    {
        orders.Add(new Order(request.Id));
        return Task.FromResult(Result.Success());
    }
}
```

The registered UnitOfWork behavior joins an active unit of work in either mode. Without an owner, `Automatic` starts a unit of work and `Inherit` runs the method without starting one.

| Entry point | Default transaction mode |
| --- | --- |
| Query handler or `[QueryOperation]` resource method | `Inherit` |
| Command handler or `[CommandOperation]` resource method | `Automatic` |
| EventBus handler / Seeder / Hosted-service work item | `Automatic` |
| JobScheduler job / Hosted-service start-stop lifecycle | `Inherit` |

## Business outcomes and explicit abort

| Intent | Code | Effect |
| --- | --- | --- |
| Record a failed attempt | `return Result.Failure("Invalid credentials.");` | A normal return allows commit, including the attempt counter. |
| Undo writes and show a business reason | `throw new BusinessException("Stock is reserved.", ResultStatus.Conflict);` | The exception must escape the owning transaction. The [default exception handler](../../monica-infra-execution/references/exception-diagnostics.md) then returns the rejection. |
| Require a returned result to succeed | `child.EnsureSuccess(manager, "Reservation");` | Returns the original successful result. A failed step aborts the active unit of work, even if caught. |
| Explicitly stop an active transaction | `manager.Current!.Abort();` | Always throws. Further Shared work, flushing and commit are blocked. [Pass a cause](#first-failure-diagnostics) to preserve diagnostics. |

Application operations validate [result statuses](../../monica-infra-execution/references/results.md#constructing-an-outcome) before committing. An `Unknown` or undefined status raises an exception. If it escapes the owner, even flushed writes roll back. A defined failure returned normally still allows commit.

A Shared child has no savepoint. Inside the owner, check each required result before returning. For a known conflict, throw a caller-safe `BusinessException` and let it escape. For other failures, `EnsureSuccess` prevents commit even if caught. Inject `IUnitOfWorkManager manager` from the operation scope.

```csharp
// using Monica.Core.ExceptionHandling.Exceptions;
// using Monica.Core.Results;
// using Monica.Repository.UnitOfWork.Abstractions;
var child = await inventoryApi.ReserveStock(request, cancellationToken);
if (child.IsFailure() && child.Status == ResultStatus.Conflict)
    throw new BusinessException("Reservation unavailable.", ResultStatus.Conflict);
return child.EnsureSuccess(manager, "RequiredReservation");
```

`EnsureSuccess` calls `Abort` and throws `TransactionRollbackOnlyException` on failure (`InvalidOperationException` without an owner). The default handler maps an unhandled abort to `InternalError`. Returning a conflict from a catch cannot clear the abort. If a diagnostic wrapper catches a technical exception, record the original exception object privately and rethrow with `throw;`. Swallowing it can commit earlier writes.

Rolling back a transaction also undoes any failure status, `RetryCount` or error text staged inside that transaction. Persist retry or failure metadata either by leaving an earlier committed `Pending` row intact or through a short separate update after rollback completes.

Test both rejection and technical failure after a flush. Check the caller-safe result and private diagnostics. Verify unchanged business rows and no new Outbox entries in a fresh scope. If the child also runs as a standalone write, test it directly. The parent's checks cover only the nested call.

## Domain defaults and shared connections

With an application model (included by `AddApplicationInvocation()` and `AddApplicationEndpoints()`), automatic selection uses the operation's domain core assembly.

| Eligible registrations in that domain | Automatic transaction |
| --- | --- |
| One distinct `DbContextProviderType.UnitOfWork` context | Uses it automatically. |
| Several | Set `ForDomain` or the method's `ExecutionTransaction.DbContextTypes`. Ambiguity fails before the handler runs. |
| None | Reads can proceed. A shared child may enlist the first participant. |

Joint writes need the same relational provider and `DbConnection` instance. Equal connection strings alone cannot join two connections. For a typed caller with one context per domain, reuse one `SharedConnection` declaration.

```csharp
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

builder.AddMonica(monica =>
{
    monica.AddApplicationInvocation();
    var repository = monica.AddRepository();
    var ledger = repository.SharedConnection(
        () => new SqliteConnection(connectionString),
        (db, connection) => db.UseSqlite(connection));

    repository.AddDbContext<OrdersDbContext>(ledger)
        .AddDbContext<InventoryDbContext>(ledger);
});
```

Each declaration creates one connection on first use per DI scope. Let DI dispose it. Use the contexts sequentially. For atomic writes, enlist both contexts in the same writable UnitOfWork.

When one domain has both current and history contexts, select its primary explicitly. Composition validates its registration and domain ownership.

```csharp
monica.AddUnitOfWork(options =>
{
    options.ForDomain(ProductDomain.Ordering, typeof(OrderingDbContext));
});
```

Explicit `UnitOfWorkScopeOptions` take precedence over method context selection, which takes precedence over domain defaults. Without an application model, automatic selection considers all UnitOfWork registrations in the host.

Stage writes in the command's scope. Direct saves require a participant. If an operation starts without one, pending changes on a context used before selection must belong to the final transaction. A new DI scope cannot replace an active owner through the execution pipeline or a direct manager call. Use an [independent API call](#shared-and-independent-api-calls) for a separate commit.

## Work after a successful commit

For short, non-durable work inside a writable transaction, register `manager.Current!.OnCommitted(() => cache.RefreshAsync(orderId))`. The outer owner awaits all participants' actions in order after commit and disposal. Rollback or commit failure discards them.

Capture immutable inputs. Use a fresh operation for database access. Use [transactional delivery](transactional-events.md) when work must survive a crash or needs reliable retries.

If an action throws or is canceled, the owning `RunAsync` throws `TransactionPostCommitException` (`Monica.Core.Execution`). Its `TransactionId` identifies the committed unit of work. An independent child's commit gives no guarantee about the parent's outcome. The committed owner's `FirstFailure` stays null.

Check the one-based `CallbackNumber` and `CallbackCount` against registration order. Earlier actions completed, the failed action may have partial effects, and later actions were skipped. Inspect `InnerException` and correlate the log by `TraceId`. Reconcile unfinished work before retrying it. **Do not replay the committed write.** For a returned envelope, check the [post-commit error code](../../monica-infra-execution/references/exception-diagnostics.md#post-commit-failures).

## Shared and independent API calls

Generated calls default to `ApiTransaction.Shared`. For joint writes, invoke the child locally inside the owning writable UnitOfWork. Register the [participating contexts and scoped connection](#domain-defaults-and-shared-connections).

Set the required isolation on the owner. Once the physical transaction starts, omit the child's `IsolationLevel` to inherit it or match the **actual** level exactly. For example, a `Serializable` transaction accepts `Serializable` or no explicit request. An explicit `ReadCommitted` fails before the child runs, even though it is weaker.

Choose `WithTransaction(ApiTransaction.Independent)` only if the child's effects may survive the parent's failure. This immutable client view borrows the caller's scope.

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

The method's `ExecutionTransactionMode.Inherit` keeps the caller's transaction active. Only the caller can request `Independent` on the API call. On the same database, avoid letting an `Independent` child block on row locks held by its awaiting parent.

## Query contracts and failure propagation

Handler classes select intent. Each resource method declares `[QueryOperation]` or `[CommandOperation]`. Put transaction overrides on the implementation method. The HTTP verb and the DTO name do not select a transaction.

Ordinary queries default to `Inherit`. Shared queries can read the caller's flushed, uncommitted data. A Query with an explicit consistency transaction or a manual root with `UnitOfWorkScopeOptions(IsReadOnly: true)` establishes an immutable **read-only root**; a Command cannot declare this feature. `IUnitOfWork.IsReadOnly` reports the root capability. Nested read-only participants inherit it, including writability inside a writable root. Nested writable `RunAsync` (including null options) and Shared commands cannot join a read-only root.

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
public Task<Result> ApproveOrderAsync(ApproveOrder request, CancellationToken cancellationToken)
```

- Use `[ExecutionTransaction(ExecutionTransactionMode.Inherit)]` on a command that should only join existing work, such as a cache-only command. Only `Automatic` accepts a specific `IsolationLevel` or nonempty `DbContextTypes`.
- The first entry in `DbContextTypes` owns the physical transaction and Inbox/Outbox rows; additional contexts must share the same `DbConnection`.

For code outside an execution adapter, resolve `IUnitOfWorkManager` and repositories from the same DI scope and call `unitOfWork.RunAsync(..., options, cancellationToken)`. The `Monica.Repository` package provides `IUnitOfWorkManager` in `Monica.Repository.UnitOfWork.Abstractions` and `UnitOfWorkScopeOptions` in `Monica.Repository.UnitOfWork.Models`. Each manager owns one root operation. Retry in a fresh DI scope. During active writable work, `Current.FlushAsync()` and `SaveChangesAsync()` flush without committing.

## First-failure diagnostics

For a manual abort, `Abort` takes an optional `ExecutionTransactionFailure` (`Monica.Core.Execution`). Use `ExecutionTransactionFailure.FromResult("Reservation", result)` or `ExecutionTransactionFailure.FromException("Reservation", ex)`. For a required result, `result.EnsureSuccess(manager)` already supplies the calling member as the source.

`IUnitOfWork.FirstFailure` and `IExecutionTransaction.FirstFailure` keep the first explicit abort or exception escaping the owner. Returned failures and handled exceptions alone leave them `null`. `TransactionRollbackOnlyException` carries the first cause for [exception diagnostics](../../monica-infra-execution/references/exception-diagnostics.md).

## Save ownership and database commands

UnitOfWork is the sole transaction owner for transactional Outbox capture. Inside a verified managed physical transaction, `RepositoryDbContext` disables EF automatic savepoints during save (restoring the setting afterward) and faults the context on any failed save so incomplete business/Outbox capture cannot be silently reused even if caught.

- Once domain events drain, final flushing is reserved for the save pipeline: public flushes, nested work, transactional events and native business writes reject. Snapshot finalization permits participant access and `Abort(...)`, not managed writes. The scope is terminal before physical commit; commit callbacks cannot abort or start Shared work. Startup callbacks cannot save or reenter the operation; unmanaged saves before startup remain supported.
- Persistence policies, EF save callbacks, and entity-event projections must throw or call `Abort(...)` on failure; saves recheck abort after each flush. Rejections prioritize terminal state, then rollback-only, then writability and phase.
- Empty writable or unmanaged saves still execute policies/callbacks without issuing write commands when nothing is staged. Read-only saves are rejected before policies/callbacks, regardless of whether projections are enabled.
- Durable Outbox publishing and entity-event projections require a managed UnitOfWork; a manually started EF transaction alone does not enable them. See [transactional events](transactional-events.md).
