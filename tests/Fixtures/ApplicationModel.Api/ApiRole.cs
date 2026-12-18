using Monica.Application.Abstractions;
using Monica.Core.Execution;
using ApplicationModel.Domain;
using ApplicationModel.Role;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;

namespace Test.Monica.ApplicationModel;

public sealed record ApiQuery;

[ApplicationContract("Ordering", OperationIntent.Query)]
public interface IOrderingQueryApi
{
    [LocalOnly]
    Task<Result<string>> ReadAsync(ApiQuery request, CancellationToken cancellationToken = default);
}

internal sealed class QueryHandlerRead : QueryHandler<IOrderingQueryApi>
{
    public Task<Result<string>> ReadAsync(ApiQuery request, CancellationToken cancellationToken) => Task.FromResult(Result.Success("api"));
}

public class ScenarioManifest : IApplicationManifest
{
    private static readonly OperationCatalog Catalog = OperationCatalog.FromAssemblies([typeof(Worker).Assembly, typeof(ApiQuery).Assembly]);
    public IReadOnlyList<ApplicationDomainDefinition> Domains { get; } = [new("Ordering", typeof(DomainDeclaration).Assembly.GetName().Name!)];
    public IReadOnlyList<ApplicationRoleDefinition> Roles { get; } =
    [
        new("ordering.api", "Ordering", typeof(ApiQuery).Assembly.GetName().Name!),
        new("ordering.worker", "Ordering", typeof(Worker).Assembly.GetName().Name!)
    ];
    public IReadOnlyList<ApplicationOperationDefinition> Operations => Catalog.Operations.Where(op => op.DomainId == "Ordering").ToArray();
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => Catalog.ApiClients.Where(c => c.InterfaceType != typeof(IVisionQueryApi)).ToArray();
    public IReadOnlyList<ApplicationDependencyDefinition> Dependencies => Catalog.Dependencies;
}
