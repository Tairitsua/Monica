namespace Monica.ApplicationModel.Annotations;

/// <summary>Publishes a Command or Query for application callers without a public HTTP mapping.</summary>
/// <remarks>
/// Use only in *.PublishedLanguages.Domain{Domain}.Requests or a descendant, instead of HttpEndpoint.
/// Only the owning application host generates the internal POST receiver. Remote access requires
/// an explicit internal admission policy in addition to the operation's business authorization.
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class ApplicationOperationAttribute : Attribute;
