using System.Globalization;
using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationSnapshotDisplayFormatter
{
    public static string VersionLabel(long version) => string.Create(CultureInfo.InvariantCulture, $"#{version}");
    public static string VersionLabel(ConfigurationSnapshotSummary version) => VersionLabel(version.SnapshotId);

    public static string DefinitionLabel(string definitionKey)
    {
        var separator = definitionKey.LastIndexOf('.');
        return separator < 0 || separator == definitionKey.Length - 1 ? definitionKey : definitionKey[(separator + 1)..];
    }

    public static string OperatorText(ConfigurationSnapshotSummary version, string emptyText) => OperatorTextOrNull(version) ?? emptyText;
    public static string? OperatorTextOrNull(ConfigurationSnapshotSummary version) =>
        !string.IsNullOrWhiteSpace(version.ModifierName) ? version.ModifierName : !string.IsNullOrWhiteSpace(version.ModifierId) ? version.ModifierId : null;
    public static string ValueOrEmpty(string? value, string emptyText) => string.IsNullOrWhiteSpace(value) ? emptyText : value;
}
