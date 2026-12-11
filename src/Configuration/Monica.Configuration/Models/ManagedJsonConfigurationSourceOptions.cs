namespace Monica.Configuration.Models;

/// <summary>Declares the logical source identity and owned options definitions for a writable JSON file.</summary>
public sealed class ManagedJsonConfigurationSourceOptions
{
    /// <summary>Stable logical identity. Defaults to the normalized relative path, or the file name for an absolute path. Specify an explicit key to share a logical identity across different mounts.</summary>
    public string? SourceKey { get; set; }
    public string? DisplayName { get; set; }
    public string? Description { get; set; }
    /// <summary>Definition keys that write to this file.</summary>
    public IReadOnlyList<string> DefinitionKeys { get; set; } = [];
    /// <summary>Section paths that write to this file, including their descendants.</summary>
    public IReadOnlyList<string> SectionPaths { get; set; } = [];
}

internal sealed record ManagedJsonConfigurationSourceRegistration
{
    public required string Path { get; init; }
    public required string SourceKey { get; init; }
    public required string DisplayName { get; init; }
    public string? Description { get; init; }
    public bool Optional { get; init; }
    public bool ReloadOnChange { get; init; }
    public IReadOnlyList<string> DefinitionKeys { get; init; } = [];
    public IReadOnlyList<string> SectionPaths { get; init; } = [];
    internal string? PhysicalPath { get; init; }

    internal bool Owns(ConfigurationDefinition definition) =>
        DefinitionKeys.Contains(definition.DefinitionKey, StringComparer.OrdinalIgnoreCase)
        || SectionPaths.Any(section => string.Equals(section, definition.SectionPath, StringComparison.OrdinalIgnoreCase)
            || definition.SectionPath.StartsWith(section + ":", StringComparison.OrdinalIgnoreCase));

    internal static ManagedJsonConfigurationSourceRegistration Create(string path, bool optional, bool reloadOnChange,
        Action<ManagedJsonConfigurationSourceOptions>? configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var options = new ManagedJsonConfigurationSourceOptions();
        configure?.Invoke(options);
        var key = options.SourceKey ?? (System.IO.Path.IsPathRooted(path) ? System.IO.Path.GetFileName(path)
            : System.IO.Path.GetRelativePath(Environment.CurrentDirectory, System.IO.Path.GetFullPath(path))).Replace('\\', '/');
        while (key.StartsWith("./", StringComparison.Ordinal)) key = key[2..];
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new()
        {
            Path = path, SourceKey = key, Optional = optional, ReloadOnChange = reloadOnChange,
            DisplayName = options.DisplayName ?? System.IO.Path.GetFileName(path), Description = options.Description,
            DefinitionKeys = options.DefinitionKeys.ToArray(), SectionPaths = options.SectionPaths.ToArray()
        };
    }
}
