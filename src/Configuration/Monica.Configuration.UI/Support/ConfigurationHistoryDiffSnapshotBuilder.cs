using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationHistoryDiffSnapshotBuilder
{
    public static ConfigurationUnifiedVersionJsonDisplayPair Compare(ConfigurationValueHistory row, ConfigurationDefinition? definition,
        IStringLocalizer<ConfigurationUIResource> text, bool revealSensitive = false) =>
        ConfigurationJsonDisplayFormatter.Compare(row.OldValue?.Json,
            row.MutationKind == ConfigurationMutationKind.Remove ? null : row.NewValue.Json,
            ConfigurationNodes.Resolve(definition?.Root, row.LogicalPath), text, revealSensitive);

    public static ConfigurationUnifiedVersionJsonDisplayPair CompareRollback(ConfigurationValueHistory row, ConfigurationStoredValue? current,
        ConfigurationDefinition? definition, IStringLocalizer<ConfigurationUIResource> text, bool revealSensitive = false) =>
        ConfigurationJsonDisplayFormatter.Compare(current?.Json, row.OldValue?.Json,
            ConfigurationNodes.Resolve(definition?.Root, row.LogicalPath), text, revealSensitive);
}
