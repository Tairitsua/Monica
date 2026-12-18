using System.Text.Json.Serialization;
using Monica.ApplicationModel.Models;
using Monica.Configuration.Models;
using Monica.Core.Execution;

namespace Monica.BuildingBlocks.Models;

/// <summary>
/// Describes one public method without exposing <see cref="System.Reflection.MethodInfo"/>.
/// </summary>
public sealed class BuildingBlockMethodSummary
{
    /// <summary>The operation published by the application model, when available.</summary>
    public BuildingBlockOperationSummary? Operation { get; init; }

    /// <summary>Requirement links declared on this method.</summary>
    public IReadOnlyList<string> RequirementIds { get; init; } = [];

    /// <summary>
    /// Gets the method name.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the readable method signature.
    /// </summary>
    public required string Signature { get; init; }

    /// <summary>
    /// Gets the XML documentation summary when available.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Gets whether the method is static.
    /// </summary>
    public bool IsStatic { get; init; }

    /// <summary>
    /// Gets whether the method can be overridden.
    /// </summary>
    public bool IsVirtual { get; init; }

    /// <summary>
    /// Gets whether the method is abstract.
    /// </summary>
    public bool IsAbstract { get; init; }

    /// <summary>
    /// Gets whether the method returns a task-like value.
    /// </summary>
    public bool IsAsync { get; init; }
}

/// <summary>The logical operation and its owning role, independent of other methods on the same API or resource.</summary>
/// <param name="OperationId">Stable application operation identity.</param>
/// <param name="RoleId">Role owning the implementation.</param>
/// <param name="Intent">Business intent, independent of the HTTP verb.</param>
/// <param name="Exposure">All published transports, or LocalOnly when no transport is allowed.</param>
public sealed record BuildingBlockOperationSummary(
    string OperationId, string RoleId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] OperationIntent Intent,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ApplicationOperationExposure Exposure);

/// <summary>
/// Describes how one building block consumes a configuration building block.
/// </summary>
public sealed class BuildingBlockConfigurationUsage
{
    /// <summary>
    /// Gets the consuming building block.
    /// </summary>
    public required BuildingBlockReference BuildingBlock { get; init; }

    /// <summary>
    /// Gets the options accessor discovered for the consumer. The accessor alone does not determine reload behavior.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public EConfigurationUsageType UsageType { get; init; }
}

/// <summary>
/// Provides serializable configuration-specific details for a configuration building block.
/// </summary>
public sealed class BuildingBlockConfigurationDetail
{
    /// <summary>
    /// Gets the Monica.Configuration definition key.
    /// </summary>
    public required string DefinitionKey { get; init; }

    /// <summary>
    /// Gets whether values require restart. Startup values always require restart; Managed values use discovered access patterns.
    /// </summary>
    public bool? IsOffline { get; init; }

    /// <summary>
    /// Gets the reload behavior determined by Startup ownership or inferred from Managed consumer access patterns.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ConfigurationReloadBehavior? ReloadBehavior { get; init; }

    /// <summary>
    /// Gets discovered configuration consumers and their access patterns.
    /// </summary>
    public IReadOnlyList<BuildingBlockConfigurationUsage> Usages { get; init; } = [];
}

/// <summary>
/// Provides a complete serializable detail projection for one building block.
/// </summary>
public sealed class BuildingBlockDetail
{
    /// <summary>
    /// Gets the building block's catalog summary.
    /// </summary>
    public required BuildingBlockSummary Summary { get; init; }

    /// <summary>
    /// Gets building blocks that depend on this building block.
    /// </summary>
    public IReadOnlyList<BuildingBlockReference> Dependents { get; init; } = [];

    /// <summary>
    /// Gets resolved and unresolved requirement references.
    /// </summary>
    public IReadOnlyList<BuildingBlockRequirementReference> Requirements { get; init; } = [];

    /// <summary>
    /// Gets public method metadata.
    /// </summary>
    public IReadOnlyList<BuildingBlockMethodSummary> Methods { get; init; } = [];

    /// <summary>
    /// Gets readable constructor parameter type names.
    /// </summary>
    public IReadOnlyList<string> ConstructorParameters { get; init; } = [];

    /// <summary>
    /// Gets configuration-specific details when the building block represents a Monica configuration.
    /// </summary>
    public BuildingBlockConfigurationDetail? Configuration { get; init; }
}
