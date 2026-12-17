using ApplicationModel.Domain;
using ApplicationModel.Role;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;

namespace Test.Monica.ApplicationModel;

public sealed record ApiQuery;

[ApplicationContract("Ordering", "ordering.api")]
public interface IContractApi
{
    [QueryOperation, LocalOnly]
    Task<Result<string>> ReadAsync(ApiQuery request, CancellationToken cancellationToken = default);
}

internal sealed class OperationApi : IContractApi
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
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => Catalog.ApiClients.Where(c => c.InterfaceType != typeof(IContractExternal)).ToArray();
    public IReadOnlyList<ApplicationDependencyDefinition> Dependencies => Catalog.Dependencies;
}
