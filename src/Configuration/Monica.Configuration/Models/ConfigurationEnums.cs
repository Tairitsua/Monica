using Monica.Configuration.Annotations;

namespace Monica.Configuration.Models;

/// <summary>
/// Describes the structural role of a configuration schema node.
/// </summary>
public enum ConfigurationNodeKind
{
    Object,
    Dictionary,
    List,
    Scalar
}

/// <summary>
/// Describes the scalar value category exposed by a configuration node.
/// </summary>
public enum ConfigurationValueKind
{
    String,
    Boolean,
    Integer,
    Decimal,
    Floating,
    Enum,
    DateTime,
    TimeSpan,
    Uri,
    Json
}

/// <summary>
/// Defines how Monica derives a Microsoft configuration section path when
/// <see cref="ConfigurationAttribute.SectionPath"/> is not set explicitly.
/// </summary>
public enum ConfigurationSectionPathConvention
{
    /// <summary>
    /// Uses the short CLR type name, for example <c>K8SOptions</c>.
    /// </summary>
    ShortTypeName,

    /// <summary>
    /// Uses the CLR full type name with dots converted to configuration separators.
    /// </summary>
    ClrFullName
}

/// <summary>
/// Defines whether runtime validation findings are exposed as diagnostics or enforced as application failures.
/// </summary>
public enum ConfigurationRuntimeValidationBehavior
{
    /// <summary>
    /// Reports invalid effective values through logging and the runtime validation API while allowing application
    /// startup and managed options resolution to continue.
    /// </summary>
    DiagnosticOnly,

    /// <summary>
    /// Rejects application startup when invalid effective values are found and registers Microsoft options validators
    /// that reject later resolution of invalid managed options.
    /// </summary>
    FailFast
}

/// <summary>
/// Identifies the backing technology of a configuration store.
/// </summary>
public enum ConfigurationStoreKind
{
    File,
    Database
}

/// <summary>
/// Describes the lifecycle state of a stored configuration value.
/// </summary>
public enum ConfigurationValueState
{
    Active,
    Removed
}

/// <summary>
/// Describes the coarse mutation requested by a caller.
/// </summary>
public enum ConfigurationMutationKind
{
    Set,
    Remove
}

/// <summary>
/// Describes the final persistence state of a submitted mutation group.
/// </summary>
public enum ConfigurationMutationGroupApplyStatus
{
    /// <summary>
    /// Every submitted command was applied.
    /// </summary>
    Applied,

    /// <summary>
    /// Validation rejected the group before values, history, or a mutation-group row were persisted.
    /// </summary>
    Rejected,

    /// <summary>At least one reviewed version differs from the store. No changes were committed.</summary>
    Conflict
}

/// <summary>
/// Describes the result of one command inside a mutation group.
/// </summary>
public enum ConfigurationMutationOutcomeStatus
{
    /// <summary>
    /// The command was durably applied.
    /// </summary>
    Applied,

    /// <summary>
    /// A concurrency conflict prevented the entire group from being applied.
    /// </summary>
    Failed,

    /// <summary>
    /// Validation rejected the group before any commands were written.
    /// </summary>
    Skipped
}

/// <summary>
/// Describes a failure that happened after durable configuration persistence.
/// </summary>
public enum ConfigurationPostCommitIssueKind
{
    /// <summary>
    /// The current process could not reload its configuration projection.
    /// </summary>
    LocalReload,

    /// <summary>
    /// A distributed invalidation notifier failed.
    /// </summary>
    DistributedNotification,

}

/// <summary>
/// Describes the work requested by a distributed reload signal.
/// </summary>
public enum ConfigurationReloadSignalKind
{
    /// <summary>
    /// Reloads the supplied changed definitions.
    /// </summary>
    DefinitionsChanged,

    /// <summary>
    /// Reloads every locally known Monica definition.
    /// </summary>
    ReloadAll
}
