using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

/// <summary>One debug entry with the sensitivity supplied by its configuration schema.</summary>
internal sealed record ConfigurationDebugLine(
    int Index,
    string Key,
    string RawText,
    bool IsSensitive,
    ConfigurationSourceDescriptor? Source,
    string? DefinitionKey)
{
    internal static ConfigurationDebugLine FromEntry(ConfigurationDebugEntry entry, int index)
    {
        var value = entry.Value ?? string.Empty;
        return new(index, entry.Path, $"{entry.Path}={value.ReplaceLineEndings("\\n")}",
            entry.IsSensitive && value.Length > 0, entry.Source, entry.DefinitionKey);
    }

    internal string MaskedText => IsSensitive ? $"{Key}=••••••••" : RawText;
    internal string SearchText => IsSensitive ? Key : RawText;
    internal string GetDisplayText(bool revealed) => revealed ? RawText : MaskedText;
}
