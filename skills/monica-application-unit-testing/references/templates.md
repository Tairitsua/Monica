# Application test scenarios

Use the closest production caller. The examples are excerpts from runnable tests under `tests/` in Monica. Replace their factories, entities and APIs with your product's. The reference Ordering host uses an in-memory repository. Use a [relational scenario](#repository-writes) for rollback.

## Reference host

Start a fresh `ReferenceApiTestApplicationFactory` for each of the next two scenarios in `Test.Monica.Reference.Api/Composition/ReferenceApplicationTests.cs`.

```csharp
using var factory = new ReferenceApiTestApplicationFactory();
var token = TestContext.Current.CancellationToken;
await using var app = await factory.CreateAsync(cancellationToken: token);
```

## Typed operations

With the [reference host](#reference-host), resolve the scoped [domain API](../../monica-application-building-blocks/references/templates/application-contract.md). This product takes request DTOs. The [simpler approval template](../../monica-application-building-blocks/references/templates/operation.md#approve-an-order) takes an ID. Follow your generated signatures.

```csharp
await using var scope = app.CreateScope(token);
var commands = scope.Resolve<IOrderingCommandApi>();
var queries = scope.Resolve<IOrderingQueryApi>();
var created = await commands.CreateOrderAsync(new InputCreateOrder("MANUAL-1003", "Manual customer", 125m), token);
Assert.Equal(ResultStatus.Ok, created.Status);
Assert.NotNull(created.Data);
var approved = await commands.ApproveOrderAsync(new InputApproveOrder(created.Data.Id), token);
Assert.Equal(ResultStatus.Ok, approved.Status);
Assert.Equal(OrderStatus.Approved, approved.Data!.Status);
var listed = await queries.GetOrdersAsync(token);
Assert.Equal(ResultStatus.Ok, listed.Status);
Assert.Contains(listed.Data!, order => order.Id == created.Data.Id && order.Status == OrderStatus.Approved);
```

## HTTP operations

Start the [reference host](#reference-host) with its two seeded orders. Use `Microsoft.AspNetCore.TestHost` for the receiving server.

```csharp
using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
var recent = await client.GetStringAsync("/api/v1/Ordering/reports/recent-orders", token);
using var report = JsonDocument.Parse(recent);
Assert.Equal(2, report.RootElement.GetProperty("data").GetArrayLength());
```

Use `SendAsync` to assert a rejection and its safe body. Check [binding and role admission](../../monica-infra-web/references/endpoints-and-execution.md#role-owned-endpoint-admission) on the receiver.

## Shared local calls

In `Test.Monica.Web/Application/TransactionBoundaryTests.cs`, two contexts [share one connection](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls). The parent deliberately accepts a failed child result after flush. Both rows commit. An exception escaping the parent rolls both back. Check stored rows from a fresh scope.

```csharp
[Theory]
[InlineData(false, false, 2)]
[InlineData(true, false, 0)]
[InlineData(false, true, 2)]
public async Task Shared_WhenNestedContextsUseOneConnection_ShouldCommitOrRollbackTogether(bool failParent, bool failChild, int rows)
{
    var token = TestContext.Current.CancellationToken;
    await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
    await using var caller = app.CreateScope(token);
    var result = await caller.Resolve<IOrderingCommandApi>().CoordinateAsync(new(FailParent: failParent, FailChild: failChild), token);
    Assert.Equal(rows == 0 ? ResultStatus.InternalError : ResultStatus.Ok, result.Status);
    if (rows > 0 && !failChild)
    {
        Assert.Equal(result.Data!.ScopeId, result.Data.ChildScopeId);
        Assert.Equal(result.Data.ScopeId, result.Data.GrandchildScopeId);
    }
    await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Equal(rows, await db.Entries.CountAsync(ct)), token);
}
```

## Remote typed calls

For [remote delivery](../../monica-infra-execution/references/invocation.md#application-hosts-placement-and-authority), exercise both hosts. In `Test.Monica.Reference.Api/Composition/InternalOperationTests.cs`, `source` runs Ordering and `ordering` records calls to the [admitted Reporting receiver](../../monica-infra-execution/references/caller-context-and-authority.md#authenticate-the-receiving-transport). `ROUTE` is its internal backlog route. Check rejection before any send, then the successful request outside the transaction.

```csharp
var api = scope.Resolve<IOrderingQueryApi>();
var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Resolve<IUnitOfWorkManager>().RunAsync(async () =>
{
    await api.GetOrderBacklogAsync(token);
}, new UnitOfWorkScopeOptions([typeof(ReferenceApiTestApplicationFactory.BacklogContext)]), token));
Assert.Contains("Independent", failure.Message);
Assert.Empty(ordering.Calls);
await using var background = source.CreateScope(token);
var result = await background.Resolve<IOrderingQueryApi>().GetOrderBacklogAsync(token);
Assert.True(result.IsSuccess(), result.Message);
Assert.Equal(2, result.Data!.DraftOrders);
var call = Assert.Single(ordering.Calls);
Assert.Equal(HttpMethod.Post, call.Method);
Assert.Equal(ROUTE, call.Path);
```

## Recurring jobs

Import `Monica.Testing.Hosting`. In a dedicated `app.CreateScope(token)`, call `await scope.ExecuteRecurringJobAsync<WorkerRefreshOrders>("refresh-orders-test");`. This uses the host pipeline and scope token. With JobScheduler registered, `IJobExecutionContext.InstanceId` exposes the supplied identity during the attempt.

Use a Manual scheduler host to verify claims, retries or durable history. Synthetic attempts skip those steps. Raw fixtures call the job directly.

## Repository writes

Use a [scenario factory](standards.md#factory-rules) with [database isolation](database-isolation.md). Import `Monica.Testing.Persistence`. `ExecuteAsync` starts the write pipeline in a fresh scope and requires `IUnitOfWorkManager`. Wrapping a generated command in it would change the transaction under test.

`Test.Monica.Persistence/Repository/UnitOfWork/UnitOfWorkRepositoryCommitTests.cs` stages an entity with an Outbox projection. Run both with and without a flush. `Token` is the test cancellation token.

```csharp
[Theory]
[InlineData(false)]
[InlineData(true)]
public async Task ExecuteAsync_WhenHandlerFails_ShouldRollBackStagedAndFlushedWrites(bool flush)
{
    await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
    var expected = new InvalidOperationException("handler failed");
    var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(async scope =>
    {
        scope.Resolve<IRepository<SoftDeleteAuditRow>>().Add(new() { Title = "must roll back" });
        if (flush) await scope.Resolve<TestRepositoryDbContext>().SaveChangesAsync(Token);
        throw expected;
    }, cancellationToken: Token));
    Assert.Same(expected, thrown);
    await app.ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Token);
    await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
    {
        Assert.Equal(0, await db.SoftDeleteRows.CountAsync(ct));
        Assert.Equal(0, await db.Set<OutboxMessage>().CountAsync(ct));
    }, Token);
}
```

Also verify the [normal return path](../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort) with a failed result. Use `SeedAsync<TContext, TResult>` and save explicitly when setup needs committed rows. `VerifyAsync` reads them from a new scope.

## Durable notification scenario

Use the scoped EventBus gateway and a recording `IEventTransport`. For immediate publications, configure `RecordingEventBus.OnPublishAsync` to inject a rejection or cancellation before dispatch. Disable competing dispatchers. Trigger the production operation, verify the committed `[Outbox]` payload and a null `DeliveredAtUtc` in a fresh scope, then call `app.DrainOutboxAsync<TContext>(cancellationToken: token)` and check delivery. Simulate a failure before acknowledgment to check stable identity, idempotency and any `[Inbox]` deduplication. Verify [before-commit effects](../../monica-infra-persistence/references/transactional-events.md) separately.
