using ApplicationModel.Domain;
using ApplicationModel.Role;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.Execution;
using Monica.Core.Results;
using Monica.ApplicationModel.Annotations;

namespace Test.Monica.ApplicationModel;

public sealed record ExternalQuery;
public sealed record ExternalRequiredQuery;

[ApplicationContract("Vision", OperationIntent.Query)]
public interface IVisionQueryApi
{
    Task<Result<string>> ReadAsync(ExternalQuery request, CancellationToken cancellationToken = default);

    [Operation(Placement = OperationPlacement.ActiveOwner)]
    Task<Result<string>> RequiredAsync(ExternalRequiredQuery request, CancellationToken cancellationToken = default);
}

public class SelectiveManifest : IApplicationManifest
{
    private readonly IApplicationManifest _local = new ScenarioManifest();
    public virtual IReadOnlyList<string> LocalAssemblies => _local.LocalAssemblies;
    public IReadOnlyList<ApplicationDomainDefinition> Domains =>
        [.. _local.Domains, new("Vision", "ApplicationModel.UnavailableDomain")];
    public IReadOnlyList<ApplicationRoleDefinition> Roles =>
        [.. _local.Roles, new("vision.ocr", "Vision", "ApplicationModel.UnavailableRole")];
    public IReadOnlyList<ApplicationOperationDefinition> Operations => OperationCatalog.FromAssemblies(
        [typeof(Worker).Assembly, typeof(ApiQuery).Assembly],
        new Dictionary<string, string> { ["Vision.Query.Read"] = "vision.ocr", ["Vision.Query.Required"] = "vision.ocr" }).Operations;
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => OperationCatalog.FromAssemblies([typeof(ApiQuery).Assembly, typeof(Worker).Assembly]).ApiClients;
}

public sealed class InconsistentSelectiveManifest : SelectiveManifest
{
    public override IReadOnlyList<string> LocalAssemblies => [typeof(DomainDeclaration).Assembly.GetName().Name!];
}
