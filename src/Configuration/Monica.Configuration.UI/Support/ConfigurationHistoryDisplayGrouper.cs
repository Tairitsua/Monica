using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationHistoryDisplayGrouper
{
    public static IReadOnlyList<ConfigurationHistoryDisplayRow> Collapse(IReadOnlyList<ConfigurationValueHistory> rows) =>
        rows.GroupBy(row => row.LogicalPath.Depth > 1 && row.MutationGroupId is not null
            ? (row.MutationGroupId, row.DefinitionKey.ToUpperInvariant(), row.TargetSourceKey.ToUpperInvariant(),
                new LogicalPath([row.LogicalPath.Segments[0]]).ToCanonicalString(), Unique: (string?)null)
            : (null, null, null, null, Unique: row.HistoryId))
            .Select(group =>
            {
                var ordered = group.OrderByDescending(row => row.ModifiedTime).ThenByDescending(row => row.HistoryId, StringComparer.Ordinal).ToArray();
                return new ConfigurationHistoryDisplayRow(ordered[0].HistoryId,
                    ordered.Length > 1 ? new LogicalPath([ordered[0].LogicalPath.Segments[0]]) : ordered[0].LogicalPath,
                    ordered, ordered.Length > 1);
            })
            .OrderByDescending(row => row.ModifiedTime).ThenByDescending(row => row.Id, StringComparer.Ordinal).ToArray();
}

internal sealed record ConfigurationHistoryDisplayRow(string Id, LogicalPath DisplayPath, IReadOnlyList<ConfigurationValueHistory> Rows, bool IsCollapsed)
{
    public ConfigurationValueHistory Representative => Rows[0];
    public DateTimeOffset ModifiedTime => Representative.ModifiedTime;
    public long Version => Rows.Max(row => row.Version);
}
