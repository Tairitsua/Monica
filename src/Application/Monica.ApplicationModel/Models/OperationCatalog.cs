using System.Reflection;
using Monica.ApplicationModel.Abstractions;

namespace Monica.ApplicationModel.Models;

/// <summary>Associates a compiled assembly with its generated operation bindings.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class GeneratedOperationModuleAttribute(Type moduleType) : Attribute
{
    /// <summary>Gets the generated module with a public parameterless constructor.</summary>
    public Type ModuleType { get; } = moduleType;
}

/// <summary>Owns generated declarations for a single compilation. Implementation types may remain internal.</summary>
public interface IOperationModule
{
    /// <summary>Gets local and contractual declarations contributed by this assembly.</summary>
    IReadOnlyList<ApplicationOperationDefinition> Operations { get; }
    /// <summary>Gets this assembly's typed clients.</summary>
    IReadOnlyList<ApplicationApiClientDefinition> ApiClients { get; }
    /// <summary>Gets statically resolved method calls made by this assembly.</summary>
    IReadOnlyList<ApplicationDependencyDefinition> Dependencies { get; }
}

/// <summary>Joins contract declarations with locally available implementations by stable operation ID.</summary>
public sealed class OperationCatalog
{
    /// <summary>Combines generated modules. Conflicting declarations and duplicate local targets are rejected.</summary>
    /// <param name="modules">Local implementations, declarations and generated clients included in this process.</param>
    /// <param name="owners">The full operation-to-role map when the host includes only selected implementations.</param>
    public OperationCatalog(IEnumerable<IOperationModule> modules, IReadOnlyDictionary<string, string>? owners = null)
    {
        var parts = modules.ToArray();
        var operations = new List<ApplicationOperationDefinition>();
        foreach (var group in parts.SelectMany(p => p.Operations).GroupBy(op => op.OperationId, StringComparer.Ordinal)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var first = group.First();
            if (group.Any(op => op.ContractMethod != first.ContractMethod || op.MethodName != first.MethodName ||
                                op.DomainId != first.DomainId || op.Intent != first.Intent || op.Placement != first.Placement ||
                                !OperationHttpBinding.Match(op.InternalRpcBinding, first.InternalRpcBinding)) ||
                group.Count(op => op.Binding is not null) > 1 || group.Count(op => op.Binding is null) > 1)
                throw new InvalidOperationException($"Conflicting application operation '{group.Key}'.");

            var operation = group.SingleOrDefault(op => op.Binding is not null) ?? first;
            if (owners is not null && owners.TryGetValue(group.Key, out var owner))
            {
                if (operation.Binding is not null && operation.RoleId != owner)
                    throw new InvalidOperationException($"Operation '{group.Key}' is owned by '{owner}', not '{operation.RoleId}'.");
                if (operation.RoleId != owner) operation = operation with { RoleId = owner };
            }
            operations.Add(operation);
        }
        Operations = operations.AsReadOnly();
        ApiClients = Array.AsReadOnly(parts.SelectMany(p => p.ApiClients).OrderBy(c => c.InterfaceType.FullName, StringComparer.Ordinal).ToArray());
        Dependencies = Array.AsReadOnly(parts.SelectMany(p => p.Dependencies).Distinct()
            .OrderBy(d => d.SourceAssemblyName, StringComparer.Ordinal).ThenBy(d => d.SourceTypeName, StringComparer.Ordinal)
            .ThenBy(d => d.OperationId, StringComparer.Ordinal).ToArray());
    }

    /// <summary>Collects generated modules in explicit assemblies, for isolated application hosts and test fixtures.</summary>
    public static OperationCatalog FromAssemblies(IEnumerable<Assembly> assemblies,
        IReadOnlyDictionary<string, string>? owners = null) =>
        new(assemblies.Distinct().Select(a => a.GetCustomAttribute<GeneratedOperationModuleAttribute>())
            .OfType<GeneratedOperationModuleAttribute>().Select(a => (IOperationModule)Activator.CreateInstance(a.ModuleType)!), owners);

    /// <summary>Gets the joined logical operations in stable identifier order.</summary>
    public IReadOnlyList<ApplicationOperationDefinition> Operations { get; }
    /// <summary>Gets contract implementations to register in scoped DI.</summary>
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients { get; }
    /// <summary>Gets discovered contract method calls.</summary>
    public IReadOnlyList<ApplicationDependencyDefinition> Dependencies { get; }
}
