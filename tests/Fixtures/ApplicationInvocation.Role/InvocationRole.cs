using Monica.Core.Execution;
using global::ApplicationModel.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;

[assembly: ApplicationRole("ordering.invocation", DomainId.Ordering)]

namespace ApplicationInvocation.Fixtures;

public sealed record QueryOrdinary(string Name);
public sealed record CommandConstrained(int Value);

[ApplicationContract(DomainId.Ordering, OperationIntent.Query)]
public interface IInvocationQueryApi
{
    /// <summary>Reads the ordinary invocation result.</summary>
    Task<Result<int>> OrdinaryAsync(QueryOrdinary request, CancellationToken cancellationToken = default);

    [Operation(Placement = OperationPlacement.ActiveOwner)]
    Task<Result<EndpointRemoteQueryObservation>> QueryRemoteAsync(string region, EndpointRemoteQuery input,
        CancellationToken cancellationToken = default);
}

[ApplicationContract(DomainId.Ordering, OperationIntent.Command)]
public interface IInvocationCommandApi
{
    [Operation(Placement = OperationPlacement.ActiveOwner)]
    Task<Result<int>> ConstrainedAsync(CommandConstrained request, CancellationToken cancellationToken = default);
}

public sealed class InvocationLedger
{
    private int _ordinary;
    private int _constrained;
    public int OrdinaryCalls => Volatile.Read(ref _ordinary);
    public int ConstrainedCalls => Volatile.Read(ref _constrained);
    public void RecordOrdinary() => Interlocked.Increment(ref _ordinary);
    public void RecordConstrained() => Interlocked.Increment(ref _constrained);
}

public static class RoleOwnedMinimalApi
{
    public static void Map(IEndpointRouteBuilder endpoints)
        => endpoints.MapGet("/role-owned/minimal", (int requiredValue) => requiredValue).AllowAnonymous();
}

internal sealed class ResourceInvocation : ResourceService
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Get, "api/v1/Ordering/ledger")]
    public Task<Result<int>> LedgerAsync() => Task.FromResult(Result.Success(43));

    [QueryOperation, PublicHttp(ApiHttpMethod.Get, "api/v1/Ordering/inherited-ledger")]
    public Task<Result<int>> InheritedLedgerAsync() => Task.FromResult(Result.Success(44));
}

internal sealed class QueryHandlerOrdinary(InvocationLedger calls) : QueryHandler<IInvocationQueryApi>
{
    [PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/invocation/ordinary")]
    public Task<Result<int>> OrdinaryAsync(QueryOrdinary request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        calls.RecordOrdinary();
        return Task.FromResult(Result.Success(41));
    }
}

internal sealed class CommandHandlerConstrained(InvocationLedger calls) : CommandHandler<IInvocationCommandApi>
{
    [PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/invocation/constrained")]
    public Task<Result<int>> ConstrainedAsync(CommandConstrained request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        calls.RecordConstrained();
        return Task.FromResult(Result.Success(42));
    }
}
