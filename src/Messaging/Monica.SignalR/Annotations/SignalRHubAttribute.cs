namespace Monica.SignalR.Annotations;

/// <summary>
/// Marks a hub or standalone client contract for SignalR Swagger documentation.
/// </summary>
/// <param name="path">Synthetic hub path; defaults to the annotated type name.</param>
/// <param name="autoDiscoverMethods">Whether to document eligible public methods without explicit annotations.</param>
/// <param name="tag">Operation tag; defaults to the annotated type name.</param>
/// <param name="description">Optional tag description.</param>
/// <param name="documentNames">Candidate documents; null uses the configured defaults, and an empty array selects all documents.</param>
/// <param name="hubMethodsScan">Whether to include inherited business methods; defaults to declared methods only.</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, Inherited = false)]
public sealed class SignalRHubAttribute(
    string? path = null,
    bool autoDiscoverMethods = false,
    string? tag = null,
    string? description = null,
    string[]? documentNames = null,
    SignalRHubMethodsScan hubMethodsScan = SignalRHubMethodsScan.DeclaredOnly) : Attribute
{
    /// <summary>Gets the synthetic hub path, if explicitly configured.</summary>
    public string? Path { get; } = path;

    /// <summary>Gets whether unannotated business methods are documented. Defaults to false.</summary>
    public bool AutoDiscoverMethods { get; } = autoDiscoverMethods;

    /// <summary>Gets the optional operation tag and native document group.</summary>
    public string? Tag { get; } = tag;

    /// <summary>Gets the optional tag description.</summary>
    public string? Description { get; } = description;

    /// <summary>Gets the candidate document names; an empty array overrides the global selection.</summary>
    public string[]? DocumentNames { get; } = documentNames;

    /// <summary>Gets the business-method discovery scope.</summary>
    public SignalRHubMethodsScan HubMethodsScan { get; } = hubMethodsScan;
}
