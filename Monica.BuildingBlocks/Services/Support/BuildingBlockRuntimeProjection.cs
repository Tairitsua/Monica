using System.Reflection;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.BuildingBlocks.Models;
using Monica.Core.ApplicationRoles;

namespace Monica.BuildingBlocks.Services.Support;

internal sealed class BuildingBlockRuntimeProjection
{
    private readonly IApplicationModel? _model;
    private readonly IReadOnlyDictionary<string, ApplicationDomainDefinition> _domains;
    private readonly IReadOnlyDictionary<string, ApplicationRoleDefinition> _roles;
    private readonly IReadOnlyDictionary<Type, ApplicationOperationDefinition[]> _handlerOperations;
    private readonly IReadOnlyDictionary<string, RoleHealthEntrySnapshot> _health;

    internal BuildingBlockRuntimeProjection(IApplicationModel? model, RoleHealthSnapshot? health)
    {
        _model = model;
        _domains = model?.Domains.Values.ToDictionary(domain => domain.AssemblyName, StringComparer.Ordinal)
            ?? new Dictionary<string, ApplicationDomainDefinition>();
        _roles = model?.Roles.Values.ToDictionary(role => role.AssemblyName, StringComparer.Ordinal)
            ?? new Dictionary<string, ApplicationRoleDefinition>();
        _handlerOperations = model?.LocalHandlers.GroupBy(binding => binding.Value)
            .ToDictionary(group => group.Key, group => group.Select(binding => model.Operations[binding.Key]).ToArray())
            ?? new Dictionary<Type, ApplicationOperationDefinition[]>();
        _health = health?.Roles.ToDictionary(role => role.RoleId, StringComparer.Ordinal)
            ?? new Dictionary<string, RoleHealthEntrySnapshot>();
    }

    internal BuildingBlockStructuralOwnership Structure(Type type, BuildingBlockKind kind)
    {
        var assembly = type.Assembly;
        var name = assembly.GetName().Name!;
        if (_roles.TryGetValue(name, out var role))
            return new(BuildingBlockStructuralTier.Role, name, role.DomainId, role.Id);
        if (_domains.TryGetValue(name, out var domain))
            return new(BuildingBlockStructuralTier.DomainCore, name, domain.Id,
                BackgroundRoleId: IsBackgroundWork(kind) ? domain.BackgroundRole : null);
        if (assembly == Assembly.GetEntryAssembly() || assembly.IsDefined(typeof(ApplicationHostAttribute)))
            return new(BuildingBlockStructuralTier.Host, name);

        return new(BuildingBlockStructuralTier.Platform, name,
            PublishedDomainId: _model?.Operations.GetValueOrDefault(type)?.DomainId);
    }

    internal BuildingBlockRuntimePosture Posture(Type type, BuildingBlockStructuralOwnership structure)
    {
        if (_model is null)
            return new(BuildingBlockRuntimeStatus.NotApplicable, true);

        var request = _model.Operations.GetValueOrDefault(type);
        var handlerOperations = _handlerOperations.GetValueOrDefault(type);
        var required = request?.RequiredRole ?? CommonRequiredRole(handlerOperations);
        var roleId = required ?? structure.RoleId ?? structure.BackgroundRoleId;
        var available = request is null || _model.LocalHandlers.ContainsKey(type);
        if (request is not null && !available)
            return new(BuildingBlockRuntimeStatus.Inactive, false, required, request.RoleId,
                _model.RoleApplications.GetValueOrDefault(request.RoleId), _health.GetValueOrDefault(request.RoleId)?.EffectiveCriticality);

        if (roleId is not null)
        {
            var role = _health.GetValueOrDefault(roleId);
            var latestFault = role?.Faults.MaxBy(fault => fault.OccurredAt);
            return new(Status(role), available, required, roleId, _model.RoleApplications.GetValueOrDefault(roleId),
                role?.EffectiveCriticality, latestFault?.Stage, latestFault?.Summary);
        }

        return new(structure.Tier == BuildingBlockStructuralTier.Host
                ? BuildingBlockRuntimeStatus.HostActive : BuildingBlockRuntimeStatus.Shared,
            available, IsPassiveDomainCore: structure.Tier == BuildingBlockStructuralTier.DomainCore);
    }

    internal BuildingBlockInvocation Invocation(BuildingBlockStructuralOwnership source, ApplicationOperationDefinition operation)
    {
        var model = _model!;
        var roleId = operation.RequiredRole ?? operation.RoleId;
        var appId = model.ResolveRoleAppId(roleId);
        var local = model.LocalHandlers.ContainsKey(operation.RequestType);
        var roleActive = model.IsRoleActive(roleId);
        var route = operation.RequiredRole is not null && !roleActive ? BuildingBlockInvocationRoute.RemoteRunOnRole
            : !local ? BuildingBlockInvocationRoute.RemoteArtifact
            : operation.RequiredRole is not null ? BuildingBlockInvocationRoute.LocalRunOnRole
            : source.RoleId == roleId ? BuildingBlockInvocationRoute.Local
            : BuildingBlockInvocationRoute.LocalFirst;
        var isLocal = route is BuildingBlockInvocationRoute.Local or BuildingBlockInvocationRoute.LocalFirst
            or BuildingBlockInvocationRoute.LocalRunOnRole;
        return new(route, operation.RequestType.FullName!, operation.RequiredRole, isLocal ? model.AppId : appId,
            isLocal ? Status(_health.GetValueOrDefault(roleId)) : null);
    }

    private static BuildingBlockRuntimeStatus Status(RoleHealthEntrySnapshot? role) => role?.Status switch
    {
        RoleHealthStatus.Healthy => BuildingBlockRuntimeStatus.Healthy,
        RoleHealthStatus.Degraded => BuildingBlockRuntimeStatus.Degraded,
        RoleHealthStatus.Faulted => BuildingBlockRuntimeStatus.Faulted,
        RoleHealthStatus.Inactive => BuildingBlockRuntimeStatus.Inactive,
        RoleHealthStatus.Initializing => BuildingBlockRuntimeStatus.Initializing,
        _ => BuildingBlockRuntimeStatus.NotApplicable
    };

    private static string? CommonRequiredRole(ApplicationOperationDefinition[]? operations)
    {
        if (operations is null || operations[0].RequiredRole is not { } role)
            return null;

        return operations.All(operation => operation.RequiredRole == role) ? role : null;
    }

    private static bool IsBackgroundWork(BuildingBlockKind kind) => kind is BuildingBlockKind.Seeder
        or BuildingBlockKind.HostedService or BuildingBlockKind.RecurringJob or BuildingBlockKind.TriggeredJob
        or BuildingBlockKind.DistributedEventHandler or BuildingBlockKind.LocalEventHandler;
}
