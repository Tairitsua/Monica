using Monica.Application.Abstractions;
using ApplicationModel.Domain;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Execution;
using Monica.Core.Results;
using Test.Monica.Application.Domains.Testing.Requests;

[assembly: ApplicationRole("testing", DomainId.Ordering)]

namespace Test.Monica.Application.Domains.Testing.Contracts;

[ApplicationContract(DomainId.Ordering, OperationIntent.Command)]
public interface IOrderingCommandApi
{
    Task<Result<TransactionReceipt>> CoordinateAsync(CommandCoordinate request, CancellationToken cancellationToken = default);
    Task<Result<TransactionReceipt>> TransactionChildAsync(CommandTransactionChild request, CancellationToken cancellationToken = default);
    Task<Result<string>> CommandGetAsync(CommandGet request, CancellationToken cancellationToken = default);
    Task<Result<OperationReceipt>> StoreAsync(CommandStore request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, OperationIntent.Query)]
public interface IOrderingQueryApi
{
    Task<Result<Guid>> TransactionScopeAsync(QueryTransactionScope request, CancellationToken cancellationToken = default);
    Task<Result<QueryTransactionReceipt>> ReadTransactionAsync(QueryReadTransaction request, CancellationToken cancellationToken = default);
    Task<Result<string>> QueryGetAsync(QueryGet request, CancellationToken cancellationToken = default);
    Task<Result<string>> PostAsync(QueryPost request, CancellationToken cancellationToken = default);
    Task<Result<string>> OverrideAsync(QueryOverride request, CancellationToken cancellationToken = default);
    Task<Result<QueryTransactionReceipt>> ConsistentReadAsync(QueryConsistentRead request, CancellationToken cancellationToken = default);
    Task<Result<OperationReceipt>> IdentityAsync(QueryIdentity request, CancellationToken cancellationToken = default);
}

internal sealed class QueryHandlerQueryGet : QueryHandler<IOrderingQueryApi>
{
    [PublicHttp(ApiHttpMethod.Get, "test/Testing/probe-get")]
    public Task<Result<string>> QueryGetAsync(QueryGet request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success("handled"));
}

internal sealed class QueryHandlerPost : QueryHandler<IOrderingQueryApi>
{
    [PublicHttp(ApiHttpMethod.Post, "test/Testing/probe")]
    public Task<Result<string>> PostAsync(QueryPost request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success("handled"));
}

internal sealed class CommandHandlerCommandGet : CommandHandler<IOrderingCommandApi>
{
    [PublicHttp(ApiHttpMethod.Get, "test/Testing/probe")]
    public Task<Result<string>> CommandGetAsync(CommandGet request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success("handled"));
}

internal sealed class QueryHandlerOverride : QueryHandler<IOrderingQueryApi>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic)]
    [PublicHttp(ApiHttpMethod.Post, "test/Testing/probe-override")]
    public Task<Result<string>> OverrideAsync(QueryOverride request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success("handled"));
}
