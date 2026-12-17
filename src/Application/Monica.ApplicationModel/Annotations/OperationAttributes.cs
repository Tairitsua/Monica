namespace Monica.ApplicationModel.Annotations;

/// <summary>Declares the owning domain and role of a shared, non-generic application interface.</summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class ApplicationContractAttribute(object domainId, string roleId) : Attribute
{
    /// <summary>Gets the owning application domain.</summary>
    public string DomainId { get; } = DomainIdentifier.Normalize(domainId);
    /// <summary>Gets the only role permitted to implement the contract.</summary>
    public string RoleId { get; } = roleId;
    /// <summary>Gets or sets the minimum execution placement for all methods.</summary>
    public OperationPlacement Placement { get; set; }
}

/// <summary>Declares additional HTTP operations implemented by a role. Contract methods retain their own paths.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class OperationGroupAttribute(string prefix = "") : Attribute
{
    /// <summary>Gets the path prefix for group-owned methods relative to the application root.</summary>
    public string Prefix { get; } = prefix;
    /// <summary>Gets or sets public HTTP documentation tags.</summary>
    public string[] Tags { get; set; } = [];
}

/// <summary>Controls whether a packaged role must be active to run a typed local call.</summary>
public enum OperationPlacement
{
    /// <summary>Prefer a healthy implementation in the process even on a passive replica.</summary>
    LocalWhenAvailable,
    /// <summary>Run only on a host that has activated the owning role.</summary>
    ActiveOwner
}

/// <summary>Identifies an operation by its declaring method. Input types carry no execution policy.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public abstract class OperationAttribute : Attribute
{
    /// <summary>Optionally pins the operation ID across declaration renames. Defaults to domain.type.method.</summary>
    public string? Id { get; set; }
    /// <summary>Optionally tightens the contract placement to ActiveOwner.</summary>
    public OperationPlacement Placement { get; set; }
}

/// <summary>Declares a write operation. Its transaction mode defaults to Automatic.</summary>
public sealed class CommandOperationAttribute : OperationAttribute;

/// <summary>Declares a read-only operation. Its transaction mode defaults to None.</summary>
public sealed class QueryOperationAttribute : OperationAttribute;

/// <summary>Exposes an operation over HTTP. Multiple contract bindings require one canonical outgoing binding.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class PublicHttpAttribute(ApiHttpMethod method, string route) : Attribute
{
    /// <summary>Gets the transport verb, independent of the operation intent.</summary>
    public ApiHttpMethod Method { get; } = method;
    /// <summary>Gets the path under the application root or group prefix.</summary>
    public string Route { get; } = route;
    /// <summary>Auto selects query for GET/DELETE and JSON body otherwise.</summary>
    public ApiRequestBinding Binding { get; set; }
    /// <summary>Selects this binding for outgoing typed calls.</summary>
    public bool Canonical { get; set; }
}

/// <summary>Publishes a contract method only on the authenticated service-to-service transport.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class InternalOperationAttribute : Attribute;

/// <summary>Requires a local implementation and prohibits all network dispatch and HTTP exposure.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class LocalOnlyAttribute : Attribute;
