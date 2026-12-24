using System.Collections.Frozen;
using Monica.Core.ApplicationRoles;
using System.Reflection;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.TypeDiscovery.Annotations;

namespace Monica.ApplicationModel.Services;

internal sealed class CompiledApplicationModel : IApplicationModel, ITypeActivationPolicy, IRolePlacement
{
    private readonly ApplicationDeployment _deployment;
    private readonly FrozenDictionary<string, ApplicationRoleDefinition> _assemblyRoles;
    private readonly FrozenSet<string> _localRoles;
    private readonly FrozenDictionary<string, ApplicationRoleDefinition> _allAssemblyRoles;
    private readonly FrozenDictionary<string, ApplicationDomainDefinition> _assemblyDomains;
    private readonly FrozenSet<string> _localAssemblies;
    private readonly bool _autonomousWork;

    public CompiledApplicationModel(IApplicationManifest manifest, ApplicationDeployment deployment, ITypeFinder finder, bool autonomousWork, string? deploymentScope)
    {
        _autonomousWork = autonomousWork;
        _deployment = deployment;
        DeploymentScope = deploymentScope;
        Domains = Unique(manifest.Domains, definition => definition.Id, "domain");
        Roles = Unique(manifest.Roles, definition => definition.Id, "role");
        var localAssemblies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assemblyName in manifest.LocalAssemblies)
        {
            ApplicationDeployment.RequireIdentifier(assemblyName, "Local assembly");
            if (!localAssemblies.Add(assemblyName))
                throw new InvalidOperationException($"Duplicate local application assembly '{assemblyName}'.");
        }
        var assemblies = finder.GetAssemblies().ToDictionary(assembly => assembly.GetName().Name!, StringComparer.Ordinal);
        var inventory = finder.GetTypes().ToHashSet();
        var ownedAssemblies = new HashSet<string>(StringComparer.Ordinal);
        var workloadOwners = new HashSet<string>(StringComparer.Ordinal);
        foreach (var domain in Domains.Values)
        {
            ApplicationDeployment.RequireIdentifier(domain.AssemblyName, "Domain assembly");
            if (!ownedAssemblies.Add(domain.AssemblyName))
                throw new InvalidOperationException($"Domain '{domain.Id}' does not own a unique assembly.");
            if (localAssemblies.Contains(domain.AssemblyName))
            {
                var declaration = RequireAssembly(domain.AssemblyName).GetCustomAttribute<ApplicationDomainAttribute>();
                if (declaration?.DomainId != domain.Id || declaration.BackgroundRole != domain.BackgroundRole)
                    throw new InvalidOperationException($"Domain '{domain.Id}' does not match its compiled assembly declaration.");
            }
            if (domain.BackgroundRole is { } backgroundRole)
            {
                ApplicationDeployment.RequireIdentifier(backgroundRole, "BackgroundRole");
                if (!Roles.TryGetValue(backgroundRole, out var owner) || owner.DomainId != domain.Id)
                    throw new InvalidOperationException($"BackgroundRole '{backgroundRole}' must name a declared role in domain '{domain.Id}'.");
            }
        }
        foreach (var role in Roles.Values)
        {
            ApplicationDeployment.RequireIdentifier(role.AssemblyName, "Role assembly");
            if (!Domains.TryGetValue(role.DomainId, out var domain) || !ownedAssemblies.Add(role.AssemblyName))
                throw new InvalidOperationException($"Role '{role.Id}' does not match a unique compiled domain/assembly declaration.");
            if (localAssemblies.Contains(role.AssemblyName))
            {
                var declaration = RequireAssembly(role.AssemblyName).GetCustomAttribute<ApplicationRoleAttribute>();
                if (declaration?.RoleId != role.Id || declaration.DomainId != role.DomainId || declaration.WorkloadOwner != role.WorkloadOwner)
                    throw new InvalidOperationException($"Role '{role.Id}' does not match its compiled assembly declaration.");
                if (!localAssemblies.Contains(domain.AssemblyName))
                    throw new InvalidOperationException($"Local role '{role.Id}' requires its domain core '{domain.Id}' in the local inventory.");
            }
            var workloadOwner = role.WorkloadOwner ?? role.Id;
            ApplicationDeployment.RequireIdentifier(workloadOwner, "Workload owner");
            if (!workloadOwners.Add(workloadOwner))
                throw new InvalidOperationException($"Workload owner '{workloadOwner}' belongs to multiple roles; shared scheduler snapshots would retire each other's definitions.");
        }
        foreach (var assemblyName in localAssemblies)
            if (!ownedAssemblies.Contains(assemblyName))
                throw new InvalidOperationException($"Local application assembly '{assemblyName}' has no declared domain or role owner.");
        foreach (var assembly in assemblies.Values)
        {
            if ((assembly.GetCustomAttribute<ApplicationDomainAttribute>() is not null ||
                 assembly.GetCustomAttribute<ApplicationRoleAttribute>() is not null) &&
                !localAssemblies.Contains(assembly.GetName().Name!))
                throw new InvalidOperationException($"Annotated assembly '{assembly.GetName().Name}' is absent from the local compiled manifest. Regenerate this host's inventory.");
        }
        foreach (var roleId in RoleApplications.Keys)
            if (!Roles.ContainsKey(roleId))
                throw new InvalidOperationException($"Deployment names unknown role '{roleId}'.");
        _localRoles = Roles.Values.Where(role => localAssemblies.Contains(role.AssemblyName))
            .Select(role => role.Id).ToFrozenSet(StringComparer.Ordinal);
        // The catalog owns placement globally; only this executable's selected roles require local implementations.
        foreach (var roleId in Roles.Keys)
        {
            _ = ResolveRoleAppId(roleId);
            if (IsRoleActive(roleId) && !IsRoleAvailable(roleId))
                throw new InvalidOperationException($"Active role '{roleId}' has no implementation in this executable for AppId '{AppId}'.");
        }

        _assemblyRoles = Roles.Values.Where(role => IsRoleAvailable(role.Id))
            .ToFrozenDictionary(role => role.AssemblyName, StringComparer.Ordinal);
        _allAssemblyRoles = Roles.Values.ToFrozenDictionary(role => role.AssemblyName, StringComparer.Ordinal);
        _assemblyDomains = Domains.Values.ToFrozenDictionary(domain => domain.AssemblyName, StringComparer.Ordinal);
        _localAssemblies = localAssemblies.ToFrozenSet(StringComparer.Ordinal);
        ActiveWorkloadOwners = Array.AsReadOnly(Roles.Values.Where(role => IsRoleActive(role.Id))
            .Select(role => role.WorkloadOwner ?? role.Id).Order(StringComparer.Ordinal).ToArray());
        Operations = Unique(manifest.Operations, operation => operation.OperationId, "operation");
        Dependencies = Array.AsReadOnly(manifest.Dependencies.Distinct().ToArray());
        var routes = new HashSet<(string Method, string Path)>();
        foreach (var operation in Operations.Values)
        {
            if (!Roles.TryGetValue(operation.RoleId, out var owner) || owner.DomainId != operation.DomainId)
                throw new InvalidOperationException($"Operation '{operation.OperationId}' has no matching domain and role.");
            if (operation.Binding is { } binding)
            {
                if (!IsRoleAvailable(owner.Id) || binding.ImplementationType.Assembly.GetName().Name != owner.AssemblyName ||
                    !inventory.Contains(binding.ImplementationType))
                    throw new InvalidOperationException($"Operation '{operation.OperationId}' is bound outside its local role.");
            }
            else if (IsRoleAvailable(owner.Id))
                throw new InvalidOperationException($"Operation '{operation.OperationId}' has no local implementation in role '{owner.Id}'.");
            if (operation.ContractMethod is null && operation.PublicHttpBinding is null)
                throw new InvalidOperationException($"Operation '{operation.OperationId}' has no API or public HTTP binding.");
            if (operation.ContractMethod is { } contract && contract.IsDefined(typeof(LocalOnlyAttribute)))
            {
                if (operation.Exposure != ApplicationOperationExposure.LocalOnly)
                    throw new InvalidOperationException($"Local operation '{operation.OperationId}' cannot declare transport bindings.");
                if ((operation.Binding is null || operation.RequiredRole is { } role && !IsRoleActive(role)) &&
                    Dependencies.Any(d => d.OperationId == operation.OperationId &&
                        (!ownedAssemblies.Contains(d.SourceAssemblyName) || localAssemblies.Contains(d.SourceAssemblyName))))
                    throw new InvalidOperationException($"Local dependency '{operation.OperationId}' cannot execute in this host.");
            }
            else if ((operation.ContractMethod is not null) != (operation.InternalRpcBinding is not null))
                throw new InvalidOperationException($"Internal RPC must match a remote-capable API method for '{operation.OperationId}'.");
            if (operation.InternalRpcBinding is { } rpc &&
                (rpc.Method != "POST" || rpc.Route != "_monica/internal/v1/" + operation.OperationId ||
                 rpc.Binding != ApiRequestBinding.Body || rpc.TransportBindingId != operation.OperationId + ".InternalRpc" ||
                 rpc.ParameterSources.Count != operation.ContractMethod!.GetParameters().Count(p => p.ParameterType != typeof(CancellationToken)) ||
                 rpc.ParameterSources.Any(source => source != OperationParameterSource.RpcArgument)))
                throw new InvalidOperationException($"Invalid internal RPC binding for '{operation.OperationId}'.");
            foreach (var endpoint in operation.HttpBindings)
                if (!routes.Add((endpoint.Method, endpoint.Route.Trim('/').ToUpperInvariant())))
                    throw new InvalidOperationException($"Duplicate application route '{endpoint.Method} {endpoint.Route}'.");
        }
        foreach (var dependency in Dependencies)
            if (!Operations.ContainsKey(dependency.OperationId))
                throw new InvalidOperationException($"Application dependency from '{dependency.SourceTypeName}' names unknown operation '{dependency.OperationId}'.");

        Assembly RequireAssembly(string name) => assemblies.TryGetValue(name, out var assembly) ? assembly :
            throw new InvalidOperationException($"Compiled application assembly '{name}' is excluded from this host's discovery inventory.");
    }

    public string AppId => _deployment.AppId;
    public ApplicationDeployment Deployment => _deployment;
    internal string? DeploymentScope { get; }
    public IReadOnlyCollection<string> ActiveWorkloadOwners { get; }
    public IReadOnlyDictionary<string, ApplicationDomainDefinition> Domains { get; }
    public IReadOnlyDictionary<string, ApplicationRoleDefinition> Roles { get; }
    public IReadOnlyDictionary<string, ApplicationOperationDefinition> Operations { get; }
    public IReadOnlyList<ApplicationDependencyDefinition> Dependencies { get; }
    public IReadOnlyDictionary<string, string> RoleApplications => _deployment.RoleApplications;
    public bool IsRoleActive(string roleId) => _deployment.IsRoleActive(roleId);
    public bool IsRoleAvailable(string roleId) => _localRoles.Contains(roleId);
    public ApplicationOperationDefinition GetOperation(string operationId) => Operations.TryGetValue(operationId, out var operation)
        ? operation : throw new InvalidOperationException($"Operation '{operationId}' is not present in the compiled application manifest.");
    public string ResolveRoleAppId(string roleId) => RoleApplications.TryGetValue(roleId, out var appId) ? appId :
        throw new InvalidOperationException($"Role '{roleId}' has no owner in this deployment scope.");
    public ApplicationRoleDefinition? FindRole(Assembly assembly) => _assemblyRoles.GetValueOrDefault(assembly.GetName().Name!);

    public string? GetRoleId(Type implementationType, Type? registrationOwner = null)
    {
        var implementation = GetOwnership(implementationType);
        var declared = registrationOwner is null ? default : GetOwnership(registrationOwner);
        ValidateOwnership(implementation, declared);
        return implementation.Role?.Id ?? declared.Role?.Id ?? (declared.Domain ?? implementation.Domain)?.BackgroundRole;
    }

    public IReadOnlyList<string> GetAssignedRoles(IReadOnlyList<string> requiredByRoles)
    {
        if (requiredByRoles.Count == 0)
            throw new InvalidOperationException("RequiredByRoles must name at least one role when supplied.");
        var roles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in requiredByRoles)
            if (string.IsNullOrWhiteSpace(id) || !Roles.ContainsKey(id) || !roles.Add(id))
                throw new InvalidOperationException($"RequiredByRoles contains an unknown or duplicate role '{id}'.");
        return roles.Where(IsRoleActive).Order(StringComparer.Ordinal).ToArray();
    }

    public ActivationMode GetActivation(Type implementationType, TypeActivationKind kind, Type? registrationOwner = null)
    {
        ArgumentNullException.ThrowIfNull(implementationType);
        var implementation = GetOwnership(implementationType);
        var declared = registrationOwner is null ? default : GetOwnership(registrationOwner);
        ValidateOwnership(implementation, declared);
        if (!IsIncluded(implementation) || !IsIncluded(declared)) return ActivationMode.Disabled;
        if (kind == TypeActivationKind.Service) return ActivationMode.Automatic;
        if (kind is TypeActivationKind.Seeder or TypeActivationKind.HostedService
            && implementationType.IsDefined(typeof(ProcessLocalAttribute), inherit: false))
            return ActivationMode.Automatic;
        var role = ResolveOwner(implementation, declared, requireBackgroundRole: kind != TypeActivationKind.Endpoint);
        if (role is not null && !IsRoleActive(role.Id)) return ActivationMode.Disabled;
        if (kind == TypeActivationKind.Endpoint) return ActivationMode.Automatic;
        return _autonomousWork ? ActivationMode.Automatic : ActivationMode.Manual;
    }

    private (ApplicationRoleDefinition? Role, ApplicationDomainDefinition? Domain, string? Assembly) GetOwnership(Type type)
    {
        var name = type.Assembly.GetName().Name!;
        var role = _allAssemblyRoles.GetValueOrDefault(name);
        var domain = role is not null ? Domains[role.DomainId] : _assemblyDomains.GetValueOrDefault(name);
        if (role is null && domain is null && (type.Assembly.IsDefined(typeof(ApplicationRoleAttribute))
            || type.Assembly.IsDefined(typeof(ApplicationDomainAttribute))))
            throw new InvalidOperationException($"Owned implementation '{type.FullName}' is absent from the compiled application inventory.");
        return (role, domain, domain is null ? null : name);
    }

    private bool IsIncluded((ApplicationRoleDefinition? Role, ApplicationDomainDefinition? Domain, string? Assembly) owner)
        => owner.Assembly is null || _localAssemblies.Contains(owner.Assembly);

    private static void ValidateOwnership(
        (ApplicationRoleDefinition? Role, ApplicationDomainDefinition? Domain, string? Assembly) implementation,
        (ApplicationRoleDefinition? Role, ApplicationDomainDefinition? Domain, string? Assembly) declared)
    {
        if (implementation.Role is { } implementationRole && declared.Role is { } declaredRole && implementationRole.Id != declaredRole.Id
            || implementation.Domain is { } implementationDomain && declared.Domain is { } declaredDomain && implementationDomain.Id != declaredDomain.Id)
            throw new InvalidOperationException("A resource's registration owner conflicts with its declared application implementation ownership.");
    }

    private ApplicationRoleDefinition? ResolveOwner(
        (ApplicationRoleDefinition? Role, ApplicationDomainDefinition? Domain, string? Assembly) implementation,
        (ApplicationRoleDefinition? Role, ApplicationDomainDefinition? Domain, string? Assembly) declared,
        bool requireBackgroundRole)
    {
        if (implementation.Role is { } role) return role;
        if (declared.Role is { } owner) return owner;
        var domain = declared.Domain ?? implementation.Domain;
        if (domain is null || !requireBackgroundRole) return null;
        if (domain.BackgroundRole is null)
            throw new InvalidOperationException($"Domain '{domain.Id}' declares autonomous work but has no BackgroundRole.");
        return Roles[domain.BackgroundRole];
    }

    public string? GetWorkloadOwner(Type implementationType, Type? registrationOwner = null)
    {
        var implementation = GetOwnership(implementationType);
        var declared = registrationOwner is null ? default : GetOwnership(registrationOwner);
        ValidateOwnership(implementation, declared);
        var role = ResolveOwner(implementation, declared, true);
        return role is null ? null : role.WorkloadOwner ?? role.Id;
    }

    private static FrozenDictionary<string, T> Unique<T>(IEnumerable<T> definitions, Func<T, string> key, string kind)
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        var identifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in definitions)
        {
            var id = key(definition);
            ApplicationDeployment.RequireIdentifier(id, kind);
            if (!result.TryAdd(id, definition)) throw new InvalidOperationException($"Duplicate application {kind} '{id}'.");
            if (!identifiers.Add(id))
                throw new InvalidOperationException($"Application {kind} '{id}' is ambiguous under case-insensitive configuration lookup.");
        }
        return result.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
