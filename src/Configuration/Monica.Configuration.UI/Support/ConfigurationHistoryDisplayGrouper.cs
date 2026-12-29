using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationHistoryDisplayGrouper
{
    public static IReadOnlyList<ConfigurationHistoryDisplayRow> Collapse(IReadOnlyList<ConfigurationValueHistory> rows) =>
        rows.GroupBy(row => (row.MutationGroupId, Definition: row.DefinitionKey.ToUpperInvariant(),
                Unique: string.IsNullOrEmpty(row.MutationGroupId) ? row.HistoryId : null))
            .Select(group =>
            {
                var ordered = group.OrderByDescending(row => row.ModifiedTime).ThenByDescending(row => row.HistoryId, StringComparer.Ordinal).ToArray();
                return new ConfigurationHistoryDisplayRow(ordered[0].HistoryId,
                    CommonPath(ordered),
                    ordered, ordered.Length > 1);
            })
            .OrderByDescending(row => row.ModifiedTime).ThenByDescending(row => row.Id, StringComparer.Ordinal).ToArray();

    private static LogicalPath CommonPath(ConfigurationValueHistory[] rows)
    {
        var first = rows[0].LogicalPath;
        if (rows.Length == 1) return first;
        var depth = first.Depth;
        foreach (var row in rows.AsSpan(1))
        {
            var length = 0;
            while (length < depth && length < row.LogicalPath.Depth &&
                first.Segments[length].Equals(row.LogicalPath.Segments[length])) length++;
            depth = length;
            if (depth == 0) return LogicalPath.Root;
        }

        return new LogicalPath(first.Segments.Take(depth).ToArray());
    }
}

internal sealed record ConfigurationHistoryDisplayRow(string Id, LogicalPath DisplayPath, IReadOnlyList<ConfigurationValueHistory> Rows, bool IsCollapsed)
{
    public ConfigurationValueHistory Representative => Rows[0];
    public DateTimeOffset ModifiedTime => Representative.ModifiedTime;
    public long Version => Rows.Max(row => row.Version);
}
