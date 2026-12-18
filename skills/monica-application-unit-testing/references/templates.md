# Application test scenarios

Select the path a production caller uses. The first two examples follow `tests/Test.Monica.Reference.Api/Composition/ReferenceApplicationTests.cs` in the Monica checkout. Its `ReferenceApiTestApplicationFactory` composes the Ordering host with an in-memory repository. Replace that factory and the product types with your own. Use a relational scenario to prove commit or rollback.

## Typed operations

Resolve a scoped [domain API](../../monica-application-building-blocks/references/templates/application-contract.md) and await the generated client. The [invocation module](../../monica-infra-execution/references/invocation.md) dispatches each call to its operation. The host activates handlers privately.

```csharp
using var factory = new ReferenceApiTestApplicationFactory();
var token = TestContext.Current.CancellationToken;
await using var app = await factory.CreateAsync(cancellationToken: token);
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

A shared caller scope alone does not join these calls into one transaction. To verify joint success, invoke the coordinating command and inspect all participating stores after success and after explicit abort. See [transaction participation](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls).

## HTTP operations

Start a fresh instance of the same fixture with its two seeded orders. Repeat the factory, token and application setup above. Import `Microsoft.AspNetCore.Hosting.Server`, `Microsoft.AspNetCore.TestHost`, `Microsoft.Extensions.DependencyInjection` and `System.Text.Json`.

```csharp
using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
var recent = await client.GetStringAsync("/api/v1/Ordering/reports/recent-orders", token);
using var report = JsonDocument.Parse(recent);
Assert.Equal(2, report.RootElement.GetProperty("data").GetArrayLength());
```

For a rejection, send the request with `GetAsync` or `SendAsync` and assert the status and safe body. Check [binding and role admission](../../monica-infra-web/references/endpoints-and-execution.md) on the receiving host. For a remote typed call, exercise the [internal receiver](../../monica-infra-execution/references/caller-context-and-authority.md#authenticate-the-receiving-transport) separately. A public route can succeed while internal admission denies the same operation.

## Repository writes

For an EF scenario, keep the product's [factory](standards.md#factory-rules) and [configure the database](database-isolation.md) before build. Import `Monica.Testing.Persistence`, `Microsoft.EntityFrameworkCore` and `Monica.Repository.Persistence.Extensions`. These examples assume an application-owned `UserDbContext`, a soft-deletable `Permission` and its repository.

```csharp
var id = await app.SeedAsync<UserDbContext, long>(async (db, ct) =>
{
    var permission = new Permission { Id = 201, Name = "user:view" };
    db.Add(permission);
    await db.SaveChangesAsync(ct);
    return permission.Id;
}, token);

await app.ExecuteAsync(async scope =>
{
    var repository = scope.Resolve<IRepositoryPermission>();
    var permission = await repository.GetAsync(id, scope.CancellationToken);
    repository.Remove(permission);
}, cancellationToken: token);

await app.VerifyAsync<UserDbContext>(async (db, ct) =>
{
    var stored = await db.Permissions.IncludeSoftDeleted().AsNoTracking()
        .SingleAsync(permission => permission.Id == id, ct);
    Assert.True(stored.IsDeleted);
    Assert.NotNull(stored.DeletionTime);
}, token);
```

`ExecuteAsync` gives the repository callback a fresh scope and the real execution pipeline. It requires `IUnitOfWorkManager`. Wrapping a generated command this way introduces an outer transaction and changes the behavior under test. `IncludeSoftDeleted` leaves tenant filters active.

## Durable notification scenario

Use the real scoped EventBus gateway. Replace `IEventTransport` with a recording transport before build. Trigger the production operation that stages an `[Outbox]` event, then verify its immutable payload in a fresh scope before delivery.

```csharp
await app.VerifyAsync<UserDbContext>(async (db, ct) =>
{
    var message = await db.Set<OutboxMessage>().SingleAsync(ct);
    Assert.Null(message.DeliveredAtUtc);
}, token);
await app.DrainOutboxAsync<UserDbContext>(cancellationToken: token);
```

Arrange a scenario with no competing dispatcher and assert the recorded delivery. Simulate a failure between receipt and acknowledgment to check stable message identity, idempotent effects and any `[Inbox]` deduplication. Keep [before-commit effects](../../monica-infra-persistence/references/transactional-events.md) separate from delivery assertions.
