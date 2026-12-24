using Monica.Core.ApplicationRoles;
using Monica.Core.ObservableInstance.Models;

namespace Monica.ApplicationModel.Services;

internal sealed class RoleHealthStateProvider(CompiledApplicationModel model,
    IEnumerable<IRuntimeResourceSource> sources) : IRoleHealthStateProvider
{
    public RoleHealthSnapshot GetSnapshot()
    {
        var resources = sources.SelectMany(source => source.GetResources())
            .Where(resource => resource.RoleId is not null)
            .ToLookup(resource => resource.RoleId!, resource => resource.Health, StringComparer.Ordinal);
        var entries = model.Roles.Values.OrderBy(role => role.Id, StringComparer.Ordinal).Select(role =>
        {
            var active = model.IsRoleActive(role.Id);
            var health = active ? resources[role.Id].ToArray() : [];
            return new RoleHealthEntrySnapshot(role.Id, role.DomainId, role.WorkloadOwner ?? role.Id,
                model.ResolveRoleAppId(role.Id), active ? Aggregate(health) : RoleHealthStatus.Inactive,
                health.Length, health.Count(status => status != RuntimeResourceHealth.Unknown));
        }).ToArray();
        return new RoleHealthSnapshot(model.AppId, model.Deployment.AppName, model.DeploymentScope, entries)
        {
            ApplicationCount = model.Deployment.Applications.Count
        };
    }

    private static RoleHealthStatus Aggregate(RuntimeResourceHealth[] health)
    {
        if (health.Contains(RuntimeResourceHealth.Unhealthy)) return RoleHealthStatus.Unhealthy;
        if (health.Contains(RuntimeResourceHealth.Degraded)) return RoleHealthStatus.Degraded;
        if (health.Contains(RuntimeResourceHealth.Initializing)) return RoleHealthStatus.Initializing;
        return health.Contains(RuntimeResourceHealth.Healthy) ? RoleHealthStatus.Healthy : RoleHealthStatus.Unobserved;
    }
}
