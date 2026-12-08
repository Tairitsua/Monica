using ApplicationModel.Domain;
using ApplicationModel.Role;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.Mediator;
using Monica.Core.Execution;

namespace Test.Monica.ApplicationModel;

public sealed record StoreOrder(bool Fail) : IRequest<int>;
public sealed class StoreOrderHandler(OrderingContext db, IMediator mediator) : IRequestHandler<StoreOrder, int>
{
    public async Task<int> Handle(StoreOrder request, CancellationToken cancellationToken)
    {
        db.Orders.Add(new StoredOrder { Name = "current" });
        // A nested passive call joins the same operation without trying to select another default context.
        _ = await mediator.Send(new OrdinaryQuery(), cancellationToken);
        if (request.Fail) throw new InvalidOperationException("abort");
        return 1;
    }
}
public sealed record StoreHistory : IRequest<int>;
public sealed class StoreHistoryHandler(OrderingHistoryContext db) : IRequestHandler<StoreHistory, int>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(OrderingHistoryContext)])]
    public Task<int> Handle(StoreHistory request, CancellationToken cancellationToken)
    {
        db.Orders.Add(new StoredOrder { Name = "history" });
        return Task.FromResult(1);
    }
}

public sealed class PersistenceManifest : IApplicationManifest
{
    private readonly ScenarioManifest _base = new();
    public IReadOnlyList<ApplicationDomainDefinition> Domains => _base.Domains;
    public IReadOnlyList<ApplicationRoleDefinition> Roles => _base.Roles;
    public IReadOnlyList<ApplicationOperationDefinition> Operations => [.. _base.Operations,
        Operation<StoreOrder, StoreOrderHandler>(), Operation<StoreHistory, StoreHistoryHandler>()];
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => [];
    private static ApplicationOperationDefinition Operation<TRequest, THandler>() => new(typeof(TRequest),
        typeof(THandler).FullName!, typeof(THandler).Assembly.GetName().Name!, "Ordering", "ordering.api", null);
}
