using Monica.Core.Execution;

namespace Monica.ApplicationModel.Annotations;

/// <summary>Declares a domain's typed read or write API. Individual handlers own its methods.</summary>
/// <remarks>Each method is callable locally and by authenticated internal RPC unless marked LocalOnly.</remarks>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class ApplicationContractAttribute(object domainId, OperationIntent intent) : Attribute
{
    /// <summary>Gets the owning application domain.</summary>
    public string DomainId { get; } = DomainIdentifier.Normalize(domainId);
    /// <summary>Gets the shared intent, either Command or Query.</summary>
    public OperationIntent Intent { get; } = intent;
    /// <summary>Gets or sets the minimum placement. Defaults to LocalWhenAvailable.</summary>
    public OperationPlacement Placement { get; set; }
}

/// <summary>Controls whether a packaged role must be active to run a typed local call.</summary>
public enum OperationPlacement
{
    /// <summary>Prefer a healthy implementation in the process even on a passive replica.</summary>
    LocalWhenAvailable,
    /// <summary>Run only on a host that has activated the owning role.</summary>
    ActiveOwner
}

/// <summary>Overrides identity or placement on the API method, or on a handler with no API.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public class OperationAttribute : Attribute
{
    /// <summary>Optionally pins the operation ID across declaration renames. Defaults to domain.intent.action, including the resource name before the action for resources.</summary>
    public string? Id { get; set; }
    /// <summary>Optionally tightens the contract placement to ActiveOwner.</summary>
    public OperationPlacement Placement { get; set; }
}

/// <summary>Declares a write operation. Its transaction mode defaults to <see cref="ExecutionTransactionMode.Automatic"/>.</summary>
public sealed class CommandOperationAttribute : OperationAttribute;

/// <summary>Declares a read-only operation. The default <see cref="ExecutionTransactionMode.Inherit"/> is required for HTTP streams.</summary>
public sealed class QueryOperationAttribute : OperationAttribute;

/// <summary>Exposes one operation on a single HTTP route. Each route key requires a corresponding simple method parameter.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class PublicHttpAttribute(ApiHttpMethod method, string route) : Attribute
{
    /// <summary>Gets the transport verb, independent of the operation intent.</summary>
    public ApiHttpMethod Method { get; } = method;
    /// <summary>Gets the path relative to the application root.</summary>
    public string Route { get; } = route;
    /// <summary>Auto selects query for GET/DELETE and JSON body otherwise.</summary>
    public ApiRequestBinding Binding { get; set; }
}

/// <summary>Requires a local implementation and prohibits all network dispatch and HTTP exposure.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class LocalOnlyAttribute : Attribute;
