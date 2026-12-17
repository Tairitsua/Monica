using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Execution;

namespace Monica.ApplicationModel.Models;

/// <summary>Describes a domain core without requiring a public assembly-marker type.</summary>
public sealed record ApplicationDomainDefinition(string Id, string AssemblyName, string? BackgroundRole = null);

/// <summary>Describes one role's stable identity, business ownership, and implementation assembly.</summary>
public sealed record ApplicationRoleDefinition(string Id, string DomainId, string AssemblyName, string? WorkloadOwner = null)
{
    /// <summary>Gets the role's startup criticality. Existing and unannotated manifests default to Required.</summary>
    public Monica.Core.ApplicationRoles.RoleCriticality Criticality { get; init; } = Monica.Core.ApplicationRoles.RoleCriticality.Required;
}

/// <summary>Specifies transport visibility independently of execution placement.</summary>
public enum ApplicationOperationExposure
{
    /// <summary>No transport binding.</summary>
    LocalOnly,
    /// <summary>Authenticated internal receiver only.</summary>
    Internal,
    /// <summary>One or more public HTTP bindings.</summary>
    PublicHttp
}

/// <summary>One fully resolved HTTP binding. Route is relative to the application root.</summary>
public sealed record OperationHttpBinding(string Method, string Route, string TransportBindingId,
    ApiRequestBinding Binding, bool Canonical);

/// <summary>Generated activation and invocation for one local implementation.</summary>
public interface IOperationExecutionBinding
{
    /// <summary>Gets the concrete implementation type owned by a role.</summary>
    Type ImplementationType { get; }
    /// <summary>Gets the implementation method supplying local policies.</summary>
    MethodInfo Method { get; }
    /// <summary>Registers the target under its private activation key.</summary>
    void Register(IServiceCollection services);
    /// <summary>Runs the pipeline inside the supplied operation scope with positional arguments excluding cancellation.</summary>
    Task<object?> ExecuteAsync(IServiceProvider services, object?[] arguments, CancellationToken cancellationToken,
        Guid? invocationId = null);
}

/// <summary>Declares a single logical method across local, public and internal bindings.</summary>
public sealed record ApplicationOperationDefinition(
    string OperationId,
    string DomainId,
    string RoleId,
    string MethodName,
    OperationIntent Intent,
    OperationPlacement Placement,
    ApplicationOperationExposure Exposure,
    MethodInfo? ContractMethod,
    IReadOnlyList<OperationHttpBinding> HttpBindings,
    IOperationExecutionBinding? Binding = null)
{
    /// <summary>Gets the contract or the local declaration of an HTTP-only operation.</summary>
    public MethodInfo Declaration => ContractMethod ?? Binding!.Method;
    /// <summary>Gets the role that must be active for constrained operations.</summary>
    public string? RequiredRole => Placement == OperationPlacement.ActiveOwner ? RoleId : null;
}

/// <summary>Registers a generated caller against the interface compiled into its contract assembly.</summary>
public sealed record ApplicationApiClientDefinition(Type InterfaceType, Type ImplementationType);

/// <summary>One statically resolved published API usage, independent of deployment and observed traffic.</summary>
/// <param name="SourceAssemblyName">The assembly containing the static call, including host and infrastructure callers.</param>
/// <param name="SourceTypeName">The calling type retained as navigable architecture evidence.</param>
/// <param name="OperationId">The called contract method.</param>
public sealed record ApplicationDependencyDefinition(string SourceAssemblyName, string SourceTypeName, string OperationId);

/// <summary>Assigns logical roles to one application; replicas share this placement.</summary>
public sealed class ApplicationPlacement
{
    /// <summary>Gets or sets the application's display name. Null defaults to its AppId map key.</summary>
    public string? AppName { get; set; }

    /// <summary>Gets or sets the explicitly selected roles. Prefixes do not imply sibling or child roles.</summary>
    /// <remarks>Null is invalid; explicitly use an empty array for an application with no active roles.</remarks>
    public string[]? Roles { get; set; }
}

/// <summary>Describes one immutable application entry in a validated deployment snapshot.</summary>
/// <param name="AppName">The display name, defaulted to the entry's AppId when omitted.</param>
/// <param name="Roles">The copied, read-only collection of exact role identifiers assigned to the application.</param>
public sealed record ApplicationDeploymentEntry(string AppName, IReadOnlyList<string> Roles);
