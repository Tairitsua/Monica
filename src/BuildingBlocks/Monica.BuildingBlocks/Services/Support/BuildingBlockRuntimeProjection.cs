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
    private readonly IReadOnlyDictionary<Type, ApplicationOperationDefinition[]> _operations;
    private readonly IReadOnlyDictionary<string, RoleHealthEntrySnapshot> _health;

    internal BuildingBlockRuntimeProjection(IApplicationModel? model, RoleHealthSnapshot? health)
    {
        _model = model;
        _domains = model?.Domains.Values.ToDictionary(domain => domain.AssemblyName, StringComparer.Ordinal)
            ?? new Dictionary<string, ApplicationDomainDefinition>();
        _roles = model?.Roles.Values.ToDictionary(role => role.AssemblyName, StringComparer.Ordinal)
            ?? new Dictionary<string, ApplicationRoleDefinition>();
        _operations = model?.Operations.Values
            .SelectMany(operation => new[] { operation.ContractMethod?.DeclaringType, operation.Binding?.ImplementationType }
                .OfType<Type>().Select(type => (Type: type, Operation: operation)))
            .GroupBy(entry => entry.Type)
            .ToDictionary(group => group.Key, group => group.Select(entry => entry.Operation).ToArray())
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
            PublishedDomainId: _operations.GetValueOrDefault(type)?[0].DomainId);
    }

    internal ApplicationOperationExposure? Exposure(Type type) =>
        _operations.TryGetValue(type, out var operations) && operations.All(op => op.Exposure == operations[0].Exposure)
            ? operations[0].Exposure : null;

    internal BuildingBlockOperationSummary? Operation(MethodInfo method)
    {
        var operation = _operations.GetValueOrDefault(method.DeclaringType!)?
            .FirstOrDefault(op => op.ContractMethod == method || op.Binding?.Method == method);
        return operation is null ? null : new(operation.OperationId, operation.RoleId, operation.Intent, operation.Exposure);
    }

    internal BuildingBlockRuntimePosture Posture(Type type, BuildingBlockStructuralOwnership structure)
    {
        if (_model is null)
            return new(BuildingBlockRuntimeStatus.NotApplicable, true);

        var operations = _operations.GetValueOrDefault(type);
        var required = CommonRequiredRole(operations);
        var roleId = required ?? structure.RoleId ?? structure.BackgroundRoleId;
        if (roleId is null && operations is not null && operations.All(op => op.RoleId == operations[0].RoleId))
            roleId = operations[0].RoleId;
        var available = operations is null || operations.Any(operation => operation.Binding is not null);
        if (!available && roleId is not null)
            return new(BuildingBlockRuntimeStatus.Inactive, false, required, roleId,
                _model.RoleApplications.GetValueOrDefault(roleId), _health.GetValueOrDefault(roleId)?.EffectiveCriticality);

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
        var local = operation.Binding is not null;
        var roleActive = model.IsRoleActive(roleId);
        var route = operation.RequiredRole is not null && !roleActive ? BuildingBlockInvocationRoute.RemoteActiveOwner
            : !local ? BuildingBlockInvocationRoute.RemoteArtifact
            : operation.RequiredRole is not null ? BuildingBlockInvocationRoute.LocalActiveOwner
            : source.RoleId == roleId ? BuildingBlockInvocationRoute.Local
            : BuildingBlockInvocationRoute.LocalFirst;
        var isLocal = route is BuildingBlockInvocationRoute.Local or BuildingBlockInvocationRoute.LocalFirst
            or BuildingBlockInvocationRoute.LocalActiveOwner;
        return new(route, operation.OperationId, operation.RequiredRole, isLocal ? model.AppId : appId,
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
