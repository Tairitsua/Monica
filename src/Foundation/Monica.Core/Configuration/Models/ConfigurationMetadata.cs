namespace Monica.Configuration.Models;

/// <summary>
/// Describes specialized text semantics for scalar string configuration nodes.
/// </summary>
public enum ConfigurationTextSemantic
{
    /// <summary>
    /// Treats the string as ordinary operator-facing text.
    /// </summary>
    PlainText,

    /// <summary>
    /// Treats the string as a regular expression pattern whose non-ASCII characters should be displayed and
    /// persisted with regex-compatible Unicode escapes.
    /// </summary>
    RegexPattern
}

/// <summary>
/// Describes when a configuration value can be applied by a running process.
/// </summary>
public enum ConfigurationReloadBehavior
{
    /// <summary>
    /// Inherits the reload behavior from the owning definition or parent node.
    /// </summary>
    Inherit,

    /// <summary>
    /// Monica cannot prove whether the value is observed dynamically by the running process.
    /// </summary>
    Unknown,

    /// <summary>
    /// The value can be applied by reloading configuration in the running process.
    /// </summary>
    OnlineReloadable,

    /// <summary>
    /// Restart the process to safely observe changes, including values captured at startup.
    /// </summary>
    RequiresRestart
}

/// <summary>
/// Declared impact of replacing or removing a configuration subtree, ordered from lowest to highest severity.
/// The highest impact wins across descendants and commands. This does not report reload or notification success.
/// </summary>
public enum ConfigurationChangeImpact
{
    /// <summary>All affected nodes declare online reload support.</summary>
    OnlineReloadable = 0,

    /// <summary>At least one node has unspecified behavior and none requires restart.</summary>
    NeedsReview = 1,

    /// <summary>At least one affected node requires a process restart.</summary>
    RestartRequired = 2
}
