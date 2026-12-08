using ApplicationModel.Domain;
using ApplicationModel.Role;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.Mediator;
using Monica.ApplicationModel.Annotations;

namespace Test.Monica.ApplicationModel;

public sealed record ExternalQuery : IRequest<string>;

[RunOnRole("vision.ocr")]
public sealed record ExternalRequiredQuery : IRequest<string>;

public class SelectiveManifest : IApplicationManifest
{
    private readonly IApplicationManifest _local = new ScenarioManifest();
    public virtual IReadOnlyList<string> LocalAssemblies => _local.LocalAssemblies;
    public IReadOnlyList<ApplicationDomainDefinition> Domains =>
        [.. _local.Domains, new("Vision", "ApplicationModel.UnavailableDomain")];
    public IReadOnlyList<ApplicationRoleDefinition> Roles =>
        [.. _local.Roles, new("vision.ocr", "Vision", "ApplicationModel.UnavailableRole")];
    public IReadOnlyList<ApplicationOperationDefinition> Operations =>
    [
        .. _local.Operations,
        new(typeof(ExternalQuery), "External.QueryHandler", "ApplicationModel.UnavailableRole", "Vision", "vision.ocr", null),
        new(typeof(ExternalRequiredQuery), "External.RequiredHandler", "ApplicationModel.UnavailableRole", "Vision", "vision.ocr", "vision.ocr")
    ];
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => [];
}

public sealed class InconsistentSelectiveManifest : SelectiveManifest
{
    public override IReadOnlyList<string> LocalAssemblies => [typeof(DomainDeclaration).Assembly.GetName().Name!];
}
