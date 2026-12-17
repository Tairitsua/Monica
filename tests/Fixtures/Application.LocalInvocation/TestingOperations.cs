using ApplicationModel.Domain;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Execution;
using Monica.Core.Results;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Requests;

[assembly: ApplicationRole("testing", DomainId.Ordering)]

namespace Test.Monica.Application.PublishedLanguages.DomainTesting.Contracts;

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractCoordinate
{
    [CommandOperation, PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/Coordinate")]
    Task<Result<TransactionReceipt>> Coordinate(CommandCoordinate request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractTransactionChild
{
    [CommandOperation, PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/Child")]
    Task<Result<TransactionReceipt>> TransactionChild(CommandTransactionChild request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractTransactionScope
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/Scope")]
    Task<Result<Guid>> TransactionScope(QueryTransactionScope request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractReadTransaction
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/Read")]
    Task<Result<QueryTransactionReceipt>> ReadTransaction(QueryReadTransaction request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractQueryGet
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Get, "test/Testing/probe-get")]
    Task<Result<string>> QueryGet(QueryGet request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractPost
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "test/Testing/probe")]
    Task<Result<string>> Post(QueryPost request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractCommandGet
{
    [CommandOperation, PublicHttp(ApiHttpMethod.Get, "test/Testing/probe")]
    Task<Result<string>> CommandGet(CommandGet request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractOverride
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "test/Testing/probe-override")]
    Task<Result<string>> Override(QueryOverride request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractConsistentRead
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/ConsistentRead")]
    Task<Result<QueryTransactionReceipt>> ConsistentRead(QueryConsistentRead request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractStore
{
    [CommandOperation, PublicHttp(ApiHttpMethod.Post, "test/Testing/commands/Store")]
    Task<Result<OperationReceipt>> Store(CommandStore request, CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, "testing")]
public interface IContractIdentity
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "test/Testing/queries/Identity")]
    Task<Result<OperationReceipt>> Identity(QueryIdentity request, CancellationToken cancellationToken = default);
}

internal sealed class OperationQueryGet : IContractQueryGet
{
    public Task<Result<string>> QueryGet(QueryGet request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success("handled"));
}

internal sealed class OperationPost : IContractPost
{
    public Task<Result<string>> Post(QueryPost request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success("handled"));
}

internal sealed class OperationCommandGet : IContractCommandGet
{
    public Task<Result<string>> CommandGet(CommandGet request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success("handled"));
}

internal sealed class OperationOverride : IContractOverride
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic)]
    public Task<Result<string>> Override(QueryOverride request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success("handled"));
}
