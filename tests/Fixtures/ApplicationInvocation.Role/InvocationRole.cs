using global::ApplicationModel.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.WebApi.Crud.Abstractions;

[assembly: ApplicationRole("ordering.invocation", DomainId.Ordering)]
[assembly: HttpApiContract("api/v1", DomainName = "Ordering")]

namespace ApplicationInvocation.Fixtures;

/// <summary>Reads ordinary state without requiring its ingress role to be active.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "invocation/ordinary")]
public sealed record QueryOrdinary(string Name) : IQuery<int>;

/// <summary>Executes an operation requiring its role's runtime ownership.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "invocation/constrained")]
[RunOnRole("ordering.invocation")]
public sealed record CommandConstrained(int Value) : ICommand<int>;

public sealed class InvocationLedger : ISingletonDependency
{
    private int _ordinary;
    private int _constrained;
    public int OrdinaryCalls => Volatile.Read(ref _ordinary);
    public int ConstrainedCalls => Volatile.Read(ref _constrained);
    public void RecordOrdinary() => Interlocked.Increment(ref _ordinary);
    public void RecordConstrained() => Interlocked.Increment(ref _constrained);
}

public sealed class CrudServiceLedger : ICrudApplicationService
{
    public Result<int> Get() => Result.Success(43);
}

public sealed class CrudServiceInheritedLedger : SharedCrudServiceBase, ICrudApplicationService;

[ApiController, Route("role-owned/manual")]
public sealed class RoleOwnedController : ControllerBase
{
    [HttpGet]
    public string Get() => "role-owned";
}

public static class RoleOwnedMinimalApi
{
    public static void Map(IEndpointRouteBuilder endpoints)
        => endpoints.MapGet("/role-owned/minimal", (int requiredValue) => requiredValue).AllowAnonymous();
}

public sealed class OrdinaryApiHandler(InvocationLedger calls) : ApplicationRequestHandler<QueryOrdinary, Result<int>>
{
    public override Task<Result<int>> Handle(QueryOrdinary request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        calls.RecordOrdinary();
        return Task.FromResult(Result.Success(41));
    }
}

public sealed class ConstrainedApiHandler(InvocationLedger calls) : ApplicationRequestHandler<CommandConstrained, Result<int>>
{
    public override Task<Result<int>> Handle(CommandConstrained request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        calls.RecordConstrained();
        return Task.FromResult(Result.Success(42));
    }
}
