using static Monica.Configuration.Models.ConfigurationSensitivity;
using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

/// <summary>
/// Parses Microsoft configuration debug-view lines and prevents credential-like values from being rendered by default.
/// </summary>
internal static class ConfigurationDebugValueRedactor
{
    private const string REDACTION_MARKER = "••••••••";

    /// <summary>
    /// Converts raw debug-view output into indexed, display-safe lines.
    /// </summary>
    internal static IReadOnlyList<ConfigurationDebugLine> Parse(string? debugView)
    {
        if (string.IsNullOrEmpty(debugView))
        {
            return [];
        }

        var rawLines = debugView
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');
        var sectionPath = new List<(int Indent, string Segment)>();
        var lines = new List<ConfigurationDebugLine>(rawLines.Length);

        for (var index = 0; index < rawLines.Length; index++)
        {
            var rawText = rawLines[index];
            var indent = CountIndent(rawText);
            var trimmed = rawText.Trim();
            while (sectionPath.Count > 0 && sectionPath[^1].Indent >= indent)
            {
                sectionPath.RemoveAt(sectionPath.Count - 1);
            }

            if (!trimmed.Contains('=') && trimmed.EndsWith(':'))
            {
                sectionPath.Add((indent, trimmed[..^1]));
                lines.Add(new ConfigurationDebugLine(index, rawText, BuildPath(sectionPath, null), false, rawText));
                continue;
            }

            lines.Add(CreateLine(rawText, index, sectionPath));
        }

        return lines;
    }

    private static ConfigurationDebugLine CreateLine(
        string rawText,
        int index,
        IReadOnlyList<(int Indent, string Segment)> sectionPath)
    {
        var separatorIndex = rawText.IndexOf('=');
        if (separatorIndex < 0)
        {
            return new ConfigurationDebugLine(index, rawText, rawText.Trim(), false, rawText);
        }

        var localKey = rawText[..separatorIndex].Trim();
        var rawValue = rawText[(separatorIndex + 1)..];
        var key = BuildPath(sectionPath, localKey);
        var hasValue = !string.IsNullOrEmpty(rawValue.Trim());
        var isSensitive = hasValue && (IsSensitiveKey(key) || IsSensitiveValue(rawValue));
        var maskedText = isSensitive
            ? $"{rawText[..(separatorIndex + 1)]} {REDACTION_MARKER}"
            : rawText;
        return new ConfigurationDebugLine(index, rawText, key, isSensitive, maskedText);
    }

    internal static ConfigurationDebugLine FromEntry(ConfigurationDebugEntry entry, int index)
    {
        var value = entry.Value ?? string.Empty;
        var hasValue = !string.IsNullOrEmpty(value);
        var sensitive = hasValue && (entry.IsSensitive || IsSensitiveKey(entry.Path) || IsSensitiveValue(value));
        var raw = $"{entry.Path}={value.ReplaceLineEndings("\\n")}";
        return new(index, raw, entry.Path, sensitive, sensitive ? $"{entry.Path}={REDACTION_MARKER}" : raw)
        {
            Source = entry.Source,
            DefinitionKey = entry.DefinitionKey
        };
    }

    private static string BuildPath(
        IReadOnlyList<(int Indent, string Segment)> sectionPath,
        string? localKey)
    {
        return string.Join(
            ":",
            sectionPath.Select(static section => section.Segment)
                .Append(localKey)
                .Where(static segment => !string.IsNullOrWhiteSpace(segment))
                .Select(static segment => segment!));
    }

    private static int CountIndent(string text)
    {
        var width = 0;
        foreach (var character in text)
        {
            if (character == ' ')
            {
                width++;
                continue;
            }

            if (character == '\t')
            {
                width += 4;
                continue;
            }

            break;
        }

        return width;
    }
}

/// <summary>
/// Represents one indexed configuration debug-view line with its safe display classification.
/// </summary>
internal sealed record ConfigurationDebugLine(
    int Index,
    string RawText,
    string Key,
    bool IsSensitive,
    string MaskedText)
{
    internal ConfigurationSourceDescriptor? Source { get; init; }
    internal string? DefinitionKey { get; init; }

    /// <summary>
    /// Gets text that can be searched without using a hidden sensitive value as an oracle.
    /// </summary>
    internal string SearchText => IsSensitive ? Key : RawText;

    /// <summary>
    /// Gets the line displayed for the current deliberate reveal state.
    /// </summary>
    internal string GetDisplayText(bool revealed) => IsSensitive && !revealed ? MaskedText : RawText;
}
