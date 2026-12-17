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

[ApplicationContract("Ordering", "ordering.api")]
public interface IContractStore
{
    [CommandOperation, LocalOnly]
    Task<Result<int>> StoreAsync(StoreOrder request, CancellationToken cancellationToken = default);

    [CommandOperation, LocalOnly]
    Task<Result<int>> HistoryAsync(StoreHistory request, CancellationToken cancellationToken = default);
}

internal sealed class OperationStore(OrderingContext db, OrderingHistoryContext history, IContractWorker worker) : IContractStore
{
    public async Task<Result<int>> StoreAsync(StoreOrder request, CancellationToken cancellationToken)
    {
        db.Orders.Add(new StoredOrder { Name = "current" });
        // A nested passive call joins the same operation without trying to select another default context.
        _ = await worker.OrdinaryAsync(new OrdinaryQuery(), cancellationToken);
        if (request.Fail) throw new InvalidOperationException("abort");
        return Result.Success(1);
    }

    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(OrderingHistoryContext)])]
    public Task<Result<int>> HistoryAsync(StoreHistory request, CancellationToken cancellationToken)
    {
        history.Orders.Add(new StoredOrder { Name = "history" });
        return Task.FromResult(Result.Success(1));
    }
}

public sealed class PersistenceManifest : ScenarioManifest;
