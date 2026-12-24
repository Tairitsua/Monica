using System.Reflection;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.BuildingBlocks.Models;
using Monica.Core.ObservableInstance.Models;

namespace Monica.BuildingBlocks.Services.Support;

internal sealed class BuildingBlockRuntimeProjection
{
    private readonly IApplicationModel? _model;
    private readonly IReadOnlyDictionary<string, ApplicationDomainDefinition> _domains;
    private readonly IReadOnlyDictionary<string, ApplicationRoleDefinition> _roles;
    private readonly IReadOnlyDictionary<Type, ApplicationOperationDefinition[]> _operations;
    private readonly IReadOnlyDictionary<Type, RuntimeResource> _resources;

    internal BuildingBlockRuntimeProjection(IApplicationModel? model, IEnumerable<IRuntimeResourceSource> sources)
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
        _resources = sources.SelectMany(source => source.GetResources())
            .GroupBy(resource => resource.ResourceType)
            .ToDictionary(group => group.Key, group => group.MaxBy(resource => Rank(resource.Health))!);
    }

    private static int Rank(RuntimeResourceHealth health) => health switch
    {
        RuntimeResourceHealth.Unhealthy => 4,
        RuntimeResourceHealth.Degraded => 3,
        RuntimeResourceHealth.Initializing => 2,
        RuntimeResourceHealth.Unknown => 1,
        _ => 0
    };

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
        var resource = _resources.GetValueOrDefault(type);
        if (_model is null)
            return new(Status(resource, BuildingBlockRuntimeStatus.NotApplicable), true, FaultSummary: Fault(resource));

        var operations = _operations.GetValueOrDefault(type);
        var required = CommonRequiredRole(operations);
        var roleId = required ?? structure.RoleId ?? structure.BackgroundRoleId;
        if (roleId is null && operations is not null && operations.All(op => op.RoleId == operations[0].RoleId))
            roleId = operations[0].RoleId;
        var available = operations is null || operations.Any(operation => operation.Binding is not null);
        roleId = resource?.RoleId ?? roleId;
        if (roleId is not null)
        {
            var active = _model.IsRoleActive(roleId);
            var status = !available || !active ? BuildingBlockRuntimeStatus.Inactive : Status(resource);
            return new(status, available, required, roleId, _model.RoleApplications.GetValueOrDefault(roleId),
                Fault(resource));
        }

        var fallback = structure.Tier == BuildingBlockStructuralTier.Host
            ? BuildingBlockRuntimeStatus.HostActive : BuildingBlockRuntimeStatus.Shared;
        return new(Status(resource, fallback), available, FaultSummary: Fault(resource),
            IsPassiveDomainCore: structure.Tier == BuildingBlockStructuralTier.DomainCore);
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
            isLocal && operation.Binding is { } binding ? Status(_resources.GetValueOrDefault(binding.ImplementationType)) : null);
    }

    private static string? Fault(RuntimeResource? resource) =>
        resource?.Health is RuntimeResourceHealth.Degraded or RuntimeResourceHealth.Unhealthy ? resource.Reason : null;

    private static BuildingBlockRuntimeStatus Status(RuntimeResource? resource,
        BuildingBlockRuntimeStatus fallback = BuildingBlockRuntimeStatus.Unobserved) => resource?.Health switch
    {
        RuntimeResourceHealth.Healthy => BuildingBlockRuntimeStatus.Healthy,
        RuntimeResourceHealth.Degraded => BuildingBlockRuntimeStatus.Degraded,
        RuntimeResourceHealth.Unhealthy => BuildingBlockRuntimeStatus.Unhealthy,
        RuntimeResourceHealth.Initializing => BuildingBlockRuntimeStatus.Initializing,
        RuntimeResourceHealth.Unknown => BuildingBlockRuntimeStatus.Unobserved,
        _ => fallback
    };

    private static string? CommonRequiredRole(ApplicationOperationDefinition[]? operations)
    {
        if (operations is null || operations[0].RequiredRole is not { } role)
            return null;

        return operations.All(operation => operation.RequiredRole == role) ? role : null;
    }

    private static bool IsBackgroundWork(BuildingBlockKind kind) => kind is BuildingBlockKind.Seeder
        or BuildingBlockKind.HostedService or BuildingBlockKind.DataChannelSetup or BuildingBlockKind.RecurringJob or BuildingBlockKind.TriggeredJob
        or BuildingBlockKind.DistributedEventHandler or BuildingBlockKind.LocalEventHandler;
}
