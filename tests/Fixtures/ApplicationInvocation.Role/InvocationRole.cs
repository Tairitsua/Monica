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

[ApplicationContract(DomainId.Ordering, "ordering.invocation")]
public interface IContractInvocation
{
    /// <summary>Reads the ordinary invocation result.</summary>
    [QueryOperation, PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/invocation/ordinary")]
    Task<Result<int>> OrdinaryAsync(QueryOrdinary request, CancellationToken cancellationToken = default);

    [CommandOperation(Placement = OperationPlacement.ActiveOwner), PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/invocation/constrained")]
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

[OperationGroup("api/v1/Ordering")]
internal sealed class OperationInvocation(InvocationLedger calls) : IContractInvocation
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Get, "ledger")]
    public Task<Result<int>> LedgerAsync() => Task.FromResult(Result.Success(43));

    [QueryOperation, PublicHttp(ApiHttpMethod.Get, "inherited-ledger")]
    public Task<Result<int>> InheritedLedgerAsync() => Task.FromResult(Result.Success(44));

    public Task<Result<int>> OrdinaryAsync(QueryOrdinary request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        calls.RecordOrdinary();
        return Task.FromResult(Result.Success(41));
    }

    public Task<Result<int>> ConstrainedAsync(CommandConstrained request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        calls.RecordConstrained();
        return Task.FromResult(Result.Success(42));
    }
}
