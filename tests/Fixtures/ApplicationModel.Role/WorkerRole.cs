using Monica.Application.Abstractions;
using Monica.Core.Execution;
using ApplicationModel.Domain;
using Microsoft.Extensions.Hosting;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.Core.TypeDiscovery.Annotations;

[assembly: ApplicationRole("ordering.worker", DomainId.Ordering)]

namespace ApplicationModel.Role;

public sealed record OrdinaryQuery;
public sealed record RoleQuery;

[ApplicationContract(DomainId.Ordering, OperationIntent.Query)]
public interface IWorkerQueryApi
{
    Task<Result<string>> ReadWorkerAsync(OrdinaryQuery request, CancellationToken cancellationToken = default);

    [Operation(Placement = OperationPlacement.ActiveOwner)]
    Task<Result<string>> RequiredAsync(RoleQuery request, CancellationToken cancellationToken = default);

    [LocalOnly]
    Task<Result<object>> PrivateAsync(PrivateWorkerQuery request, CancellationToken cancellationToken = default);
}

internal sealed class QueryHandlerReadWorker : QueryHandler<IWorkerQueryApi>
{
    public Task<Result<string>> ReadWorkerAsync(OrdinaryQuery request, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success("ordinary"));
}

internal sealed class QueryHandlerRequired : QueryHandler<IWorkerQueryApi>
{
    public Task<Result<string>> RequiredAsync(RoleQuery request, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success("required"));
}

public sealed class Worker : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

[ProcessLocal]
public sealed class WorkerLocalInitialization;

public sealed record PrivateWorkerQuery;

internal sealed class QueryHandlerPrivate : QueryHandler<IWorkerQueryApi>
{
    public QueryHandlerPrivate() => throw new InvalidOperationException("Admission must precede operation construction.");
    public Task<Result<object>> PrivateAsync(PrivateWorkerQuery request, CancellationToken cancellationToken)
        => throw new NotSupportedException();
}
