using ApplicationModel.Domain;
using Microsoft.Extensions.Hosting;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.Core.TypeDiscovery.Annotations;

[assembly: ApplicationRole("ordering.worker", DomainId.Ordering)]

namespace ApplicationModel.Role;

public sealed record OrdinaryQuery;
public sealed record RoleQuery;

[ApplicationContract(DomainId.Ordering, "ordering.worker")]
public interface IContractWorker
{
    [QueryOperation, InternalOperation]
    Task<Result<string>> OrdinaryAsync(OrdinaryQuery request, CancellationToken cancellationToken = default);

    [QueryOperation(Placement = OperationPlacement.ActiveOwner), InternalOperation]
    Task<Result<string>> RequiredAsync(RoleQuery request, CancellationToken cancellationToken = default);
}

internal sealed class OperationWorker : IContractWorker
{
    public Task<Result<string>> OrdinaryAsync(OrdinaryQuery request, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success("ordinary"));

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

[ApplicationContract(DomainId.Ordering, "ordering.worker")]
public interface IContractPrivateWorker
{
    [QueryOperation, LocalOnly]
    Task<Result<object>> PrivateAsync(PrivateWorkerQuery request, CancellationToken cancellationToken = default);
}

internal sealed class OperationPrivateWorker : IContractPrivateWorker
{
    public OperationPrivateWorker() => throw new InvalidOperationException("Admission must precede operation construction.");
    public Task<Result<object>> PrivateAsync(PrivateWorkerQuery request, CancellationToken cancellationToken)
        => throw new NotSupportedException();
}
