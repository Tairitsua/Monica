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
[Flags]
public enum ApplicationOperationExposure
{
    /// <summary>No transport binding.</summary>
    LocalOnly = 0,
    /// <summary>Authenticated internal receiver for a typed API.</summary>
    Internal = 1,
    /// <summary>One public HTTP binding.</summary>
    PublicHttp = 2
}

/// <summary>Where a generated HTTP binding obtains a method argument.</summary>
public enum OperationParameterSource
{
    /// <summary>An independent simple argument matching a route placeholder.</summary>
    Route,
    /// <summary>A single query-string value named after the parameter.</summary>
    Query,
    /// <summary>One object whose properties are expanded into the query string.</summary>
    QueryObject,
    /// <summary>The complete JSON request body.</summary>
    Body,
    /// <summary>One form object or file, available only on HTTP-only operations.</summary>
    Form,
    /// <summary>A typed argument in the internal RPC object keyed by its contract parameter name.</summary>
    RpcArgument
}

/// <summary>Generated inbound and outbound HTTP plan. Route is relative to the application root.</summary>
/// <param name="Method">Uppercase HTTP verb.</param>
/// <param name="Route">The original ASP.NET Core route template.</param>
/// <param name="TransportBindingId">Stable identity used in HTTP traces.</param>
/// <param name="Binding">Resolved binding for arguments outside the route.</param>
/// <param name="ParameterSources">One entry per argument in declaration order, excluding cancellation.</param>
public sealed record OperationHttpBinding(string Method, string Route, string TransportBindingId,
    ApiRequestBinding Binding, IReadOnlyList<OperationParameterSource> ParameterSources)
{
    internal static bool Match(OperationHttpBinding? a, OperationHttpBinding? b) =>
        a is null ? b is null : b is not null && a.Method == b.Method && a.Route == b.Route
        && a.TransportBindingId == b.TransportBindingId && a.Binding == b.Binding
        && a.ParameterSources.SequenceEqual(b.ParameterSources);
}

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
    /// <remarks>
    /// The receiving HTTP endpoint supplies its actual public or RPC binding as an execution feature.
    /// Local invocations omit the feature, including calls nested inside an HTTP request.
    /// </remarks>
    Task<object?> ExecuteAsync(IServiceProvider services, object?[] arguments, CancellationToken cancellationToken,
        Guid? invocationId = null, OperationHttpBinding? transport = null);
}

/// <summary>Declares a single logical method across local, public and internal bindings.</summary>
public sealed record ApplicationOperationDefinition(
    string OperationId,
    string DomainId,
    string RoleId,
    string MethodName,
    OperationIntent Intent,
    OperationPlacement Placement,
    MethodInfo? ContractMethod,
    OperationHttpBinding? PublicHttpBinding,
    OperationHttpBinding? InternalRpcBinding,
    IOperationExecutionBinding? Binding = null)
{
    /// <summary>Gets all transports available in this manifest. A remote-only contract needs no public route.</summary>
    public ApplicationOperationExposure Exposure =>
        (PublicHttpBinding is null ? ApplicationOperationExposure.LocalOnly : ApplicationOperationExposure.PublicHttp) |
        (InternalRpcBinding is null ? ApplicationOperationExposure.LocalOnly : ApplicationOperationExposure.Internal);

    /// <summary>Gets the registered bindings in public, then internal order.</summary>
    public IEnumerable<OperationHttpBinding> HttpBindings
    {
        get
        {
            if (PublicHttpBinding is not null) yield return PublicHttpBinding;
            if (InternalRpcBinding is not null) yield return InternalRpcBinding;
        }
    }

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
