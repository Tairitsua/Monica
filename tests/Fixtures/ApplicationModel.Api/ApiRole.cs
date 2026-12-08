using ApplicationModel.Domain;
using ApplicationModel.Role;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.Mediator;

namespace Test.Monica.ApplicationModel;

public sealed record ApiQuery : IRequest<string>;
public sealed class ApiHandler : IRequestHandler<ApiQuery, string>
{
    public Task<string> Handle(ApiQuery request, CancellationToken cancellationToken) => Task.FromResult("api");
}

public sealed class ScenarioManifest : IApplicationManifest
{
    public IReadOnlyList<ApplicationDomainDefinition> Domains { get; } = [new("Ordering", typeof(DomainDeclaration).Assembly.GetName().Name!)];
    public IReadOnlyList<ApplicationRoleDefinition> Roles { get; } =
    [
        new("ordering.api", "Ordering", typeof(ApiHandler).Assembly.GetName().Name!),
        new("ordering.worker", "Ordering", typeof(OrdinaryHandler).Assembly.GetName().Name!)
    ];
    public IReadOnlyList<ApplicationOperationDefinition> Operations { get; } =
    [
        Operation<ApiQuery, ApiHandler>("ordering.api"),
        Operation<OrdinaryQuery, OrdinaryHandler>("ordering.worker"),
        Operation<RoleQuery, RequiredHandler>("ordering.worker", "ordering.worker")
    ];
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => [];
    private static ApplicationOperationDefinition Operation<TRequest, THandler>(string role, string? required = null) =>
        new(typeof(TRequest), typeof(THandler).FullName!, typeof(THandler).Assembly.GetName().Name!, "Ordering", role, required);
}
