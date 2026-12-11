using System.Text.Json;
using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationDisplayValue
{
    internal const string Mask = "••••••";

    internal static string? Scalar(ConfigurationStoredValue? value)
    {
        if (value is null) return null;
        using var document = JsonDocument.Parse(value.Json);
        return document.RootElement.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => document.RootElement.GetString(),
            _ => document.RootElement.GetRawText()
        };
    }

    internal static string? Text(ConfigurationStoredValue? value, ConfigurationNodeKind kind) =>
        kind == ConfigurationNodeKind.Scalar ? Scalar(value) : value?.Json;
}
