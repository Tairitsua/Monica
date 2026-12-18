using Monica.Application.Abstractions;
using ApplicationModel.Domain;
using ApplicationModel.Role;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.Core.Execution;

namespace Test.Monica.ApplicationModel;

public sealed record StoreOrder(bool Fail);
public sealed record StoreHistory;

[ApplicationContract("Ordering", OperationIntent.Command)]
public interface IOrderingCommandApi
{
    [LocalOnly]
    Task<Result<int>> StoreAsync(StoreOrder request, CancellationToken cancellationToken = default);

    [LocalOnly]
    Task<Result<int>> HistoryAsync(StoreHistory request, CancellationToken cancellationToken = default);
}

internal sealed class CommandHandlerStore(OrderingContext db, IWorkerQueryApi worker) : CommandHandler<IOrderingCommandApi>
{
    public async Task<Result<int>> StoreAsync(StoreOrder request, CancellationToken cancellationToken)
    {
        db.Orders.Add(new StoredOrder { Name = "current" });
        // A nested passive call joins the same operation without trying to select another default context.
        _ = await worker.ReadWorkerAsync(new OrdinaryQuery(), cancellationToken);
        if (request.Fail) throw new InvalidOperationException("abort");
        return Result.Success(1);
    }
}

internal sealed class CommandHandlerHistory(OrderingHistoryContext history) : CommandHandler<IOrderingCommandApi>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(OrderingHistoryContext)])]
    public Task<Result<int>> HistoryAsync(StoreHistory request, CancellationToken cancellationToken)
    {
        history.Orders.Add(new StoredOrder { Name = "history" });
        return Task.FromResult(Result.Success(1));
    }
}

public sealed class PersistenceManifest : ScenarioManifest;
