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
    /// The value is read dynamically but requires a process restart before it is observed safely.
    /// </summary>
    RequiresRestart,

    /// <summary>
    /// The value is intentionally fixed after startup and should not be treated as hot-reloadable.
    /// </summary>
    StaticAfterStartup
}
