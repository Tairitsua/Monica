using Monica.Core.Results;
using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Monica.Core;
using Monica.Core.ApplicationRoles;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.HealthCheck.Services;

namespace Monica.HealthCheck.Facades;

/// <summary>Current-instance role health, captured only for the operational role dashboard.</summary>
public sealed record RoleHealthDashboardSnapshot(RoleHealthSnapshot Host, ReadinessProbeSnapshot? LastReadinessProbe, DateTimeOffset CheckedAt,
    IReadOnlyDictionary<string, IReadOnlyList<RoleResourceSnapshot>> Resources);

/// <summary>Last actual readiness endpoint response. Missing results mean the endpoint has not been probed.</summary>
public sealed record ReadinessProbeSnapshot(DateTimeOffset CheckedAt, HealthStatus Status,
    IReadOnlyList<ReadinessProbeEntry> Entries);

/// <summary>One readiness result and its optional static role attribution. No probe payload is retained.</summary>
public sealed record ReadinessProbeEntry(string Name, string? RoleId, HealthStatus Status);

/// <summary>Public resource metadata for a single role. Contains no implementation instance or configuration values.</summary>
public sealed record RoleResourceSnapshot(string Key, TypeActivationKind Kind, ActivationMode Mode);

/// <summary>Combines current resource health, the last readiness response and the module-owned activation inventory.</summary>
public sealed class RoleHealthFacade
{
    private readonly IPermissionAuthorizer _authorizer;
    private readonly MonicaApplication _application;
    private readonly IRoleHealthStateProvider? _roles;

    private readonly IRolePlacement? _placement;
    private readonly ReadinessProbeState _probes;

    internal RoleHealthFacade(
        IPermissionAuthorizer authorizer,
        MonicaApplication application, IRoleHealthStateProvider? roles, IRolePlacement? placement, ReadinessProbeState probes)
        => (_authorizer, _application, _roles, _placement, _probes) = (authorizer, application, roles, placement, probes);

    /// <summary>Captures read-only evidence, without executing any checks. Returns null on hosts without an application model.</summary>
    public async Task<Result<RoleHealthDashboardSnapshot?>> GetSnapshotAsync()
    {
        var decision = await _authorizer.AuthorizeAsync(HealthCheckPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<RoleHealthDashboardSnapshot?>();

        if (_roles is null || _placement is null) return Result.Success<RoleHealthDashboardSnapshot?>(null);
        var snapshot = _roles.GetSnapshot();
        var resources = _application.ActivationResources
            .Where(resource => resource.Kind != TypeActivationKind.Service)
            .Select(resource => (Role: _placement.GetRoleId(resource.ImplementationType ?? typeof(object),
                resource.Kind == TypeActivationKind.Outbox ? null : resource.RegistrationOwner), Resource: resource))
            .Where(item => item.Role is not null)
            .GroupBy(item => item.Role!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<RoleResourceSnapshot>)group
                .Select(item => new RoleResourceSnapshot(item.Resource.Key, item.Resource.Kind, item.Resource.Mode)).ToArray(),
                StringComparer.Ordinal);
        return Result.Success<RoleHealthDashboardSnapshot?>(new RoleHealthDashboardSnapshot(snapshot, _probes.Last, DateTimeOffset.UtcNow, resources));
    }
}
