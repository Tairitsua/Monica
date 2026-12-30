using Monica.ApplicationModel.Annotations;
using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Abstractions;
using Monica.Core.Execution;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Core.Results;
using Monica.EventBus.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Repository.Bulk.Abstractions;
using Monica.Repository.Outbox.Models;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Testing.Doubles;
using Test.Monica.Application.Domains.Testing.Contracts;
using Test.Monica.Application.Domains.Testing.Requests;
using Xunit;

namespace Test.Monica.Application;

public sealed class QueryHandlerReadTransaction(TransactionPrimaryContext db) : QueryHandler<IOrderingQueryApi>
{
    [PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/Read")]
    public async Task<Result<QueryTransactionReceipt>> ReadTransactionAsync(QueryReadTransaction request, CancellationToken cancellationToken)
    {
        if (request.Fault == QueryFault.Exception) throw new InvalidOperationException("Query execution failed.");
        if (request.Fault == QueryFault.Cancellation) throw new OperationCanceledException("Query execution was cancelled.");
        if (request.Fault == QueryFault.CaughtSql)
        {
            try { await db.Database.SqlQueryRaw<int>("SELECT Value FROM MissingQueryTable").ToListAsync(cancellationToken); }
            catch (DbException) { return Result.Failure<QueryTransactionReceipt>("The application handled the query failure."); }
        }
        if (request.Rejection is { } rejection)
            return rejection == ResultStatus.Unknown || !Enum.IsDefined(rejection)
                ? new Result<QueryTransactionReceipt> { Status = rejection, Message = "Query rejected." }
                : Result.Failure<QueryTransactionReceipt>("Query rejected.", rejection);
        return Result.Success(new QueryTransactionReceipt(db.Database.CurrentTransaction is not null, await db.Entries.CountAsync(cancellationToken)));
    }
}

internal sealed class ConsistencyQueryFactory : TransactionFactory
{
    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        base.ConfigureMonica(builder);
        builder.AddExecutionPipeline().AddBehavior<TrackBeforeQuery>(ExecutionBehaviorOrder.UnitOfWork - 1);
    }

    private sealed class TrackBeforeQuery(TransactionPrimaryContext db)
        : IExecutionBehavior<QueryConsistentRead, Result<QueryTransactionReceipt>>
    {
        public Task<Result<QueryTransactionReceipt>> ExecuteAsync(
            ExecutionContext<QueryConsistentRead> context, ExecutionDelegate<Result<QueryTransactionReceipt>> next)
        {
            db.Entries.Add(new OperationEntry { Name = "not owned by this query" });
            return next();
        }
    }
}

public sealed class QueryHandlerConsistentRead(TransactionPrimaryContext db, IUnitOfWorkManager manager,
    IDomainEventQueue events, IEventBus distributed, IEventBus local, IBulkWriter bulk, IOrderingCommandApi commands) : QueryHandler<IOrderingQueryApi>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(TransactionPrimaryContext)],
        IsolationLevel = IsolationLevel.Serializable)]
    [PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/ConsistentRead")]
    public async Task<Result<QueryTransactionReceipt>> ConsistentReadAsync(QueryConsistentRead request, CancellationToken cancellationToken)
    {
        Assert.True(manager.Current!.IsReadOnly);
        switch (request.Action)
        {
            case ConsistencyAction.Save:
                db.Entries.Add(new OperationEntry { Name = "rejected" });
                db.SaveChanges();
                break;
            case ConsistencyAction.SaveAsync:
                db.Entries.Add(new OperationEntry { Name = "rejected" });
                await db.SaveChangesAsync(cancellationToken);
                break;
            case ConsistencyAction.Flush:
                db.Entries.Add(new OperationEntry { Name = "rejected" });
                await manager.Current!.FlushAsync(cancellationToken);
                break;
            case ConsistencyAction.DomainEvent:
                events.Enqueue(new OrdinaryQueryNotice());
                break;
            case ConsistencyAction.Publish:
                await distributed.PublishAsync(new TransactionCompleted(), cancellationToken: cancellationToken);
                break;
            case ConsistencyAction.BulkPublish:
                await distributed.BulkPublishAsync(new[] { new TransactionCompleted(), new TransactionCompleted() }, cancellationToken: cancellationToken);
                break;
            case ConsistencyAction.LocalPublish:
                await local.PublishAsync(new TransactionCompleted(), cancellationToken: cancellationToken);
                break;
            case ConsistencyAction.NativeWrite:
                await db.ExecuteSnapshotWriteAsync([typeof(OperationEntry)], ct => db.Entries.ExecuteDeleteAsync(ct), cancellationToken);
                break;
            case ConsistencyAction.BulkInsert:
                await bulk.Insert(db, new[] { new OperationEntry { Name = "rejected" } }).ExecuteAsync(cancellationToken);
                break;
            case ConsistencyAction.SharedCommand:
                await commands.TransactionChildAsync(new(), cancellationToken);
                break;
            case ConsistencyAction.IndependentCommand:
                var child = await commands.WithTransaction(ApiTransaction.Independent).TransactionChildAsync(new(), cancellationToken);
                Assert.Equal(ResultStatus.Ok, child.Status);
                Assert.True(manager.Current!.IsReadOnly);
                break;
            case ConsistencyAction.OrdinaryEvents:
                await local.PublishAsync(new OrdinaryQueryNotice(), cancellationToken: cancellationToken);
                await distributed.PublishAsync(new OrdinaryQueryNotice(), cancellationToken: cancellationToken);
                break;
        }
        return Result.Success(new QueryTransactionReceipt(db.Database.CurrentTransaction is not null, await db.Entries.CountAsync(cancellationToken)));
    }
}

public sealed record OrdinaryQueryNotice;
