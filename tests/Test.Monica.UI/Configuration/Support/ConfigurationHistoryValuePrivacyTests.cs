using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Support;
using Monica.Testing.Localization;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationHistoryValuePrivacyTests
{
    private static readonly EchoStringLocalizer<ConfigurationUIResource> Text = new();

    [Fact]
    public void HistoryDiff_WhenKnownAncestorIsSensitive_ShouldMaskWithoutChangingLogicalPath()
    {
        var definition = UnifiedVersionPrivacyTestData.Definition() with
        {
            Root = UnifiedVersionPrivacyTestData.Definition().Root with { IsSensitive = true }
        };
        var row = Row(LogicalPath.FromProperties("Value"));
        var pair = ConfigurationHistoryDiffSnapshotBuilder.Compare(row, definition, Text);
        Assert.True(pair.HasSensitiveFields);
        Assert.DoesNotContain("old-value", pair.OriginText);
        Assert.DoesNotContain("new-value", pair.TargetText);
        Assert.Equal("Value", row.LogicalPath.ToCanonicalString());
        var revealed = ConfigurationHistoryDiffSnapshotBuilder.Compare(row, definition, Text, true);
        Assert.Contains("old-value", revealed.OriginText);
        Assert.Contains("new-value", revealed.TargetText);
    }

    [Fact]
    public void HistoryDiff_WhenPathIsUnknown_ShouldShowTheArchivedValue()
    {
        var definition = UnifiedVersionPrivacyTestData.Definition();
        var row = Row(LogicalPath.FromProperties("Removed"));
        var pair = ConfigurationHistoryDiffSnapshotBuilder.Compare(row, definition, Text);
        Assert.Contains("old-value", pair.OriginText);
        Assert.False(pair.HasSensitiveFields);
    }

    [Fact]
    public void RollbackDiff_WhenOriginalPathWasAbsent_ShouldDisplayRemoval()
    {
        var definition = UnifiedVersionPrivacyTestData.Definition();
        var row = Row(LogicalPath.FromProperties("Value")) with { OldValue = null };
        var pair = ConfigurationHistoryDiffSnapshotBuilder.CompareRollback(row,
            ConfigurationStoredValue.FromJson("\"current\""), definition, Text);
        Assert.Contains("current", pair.OriginText);
        Assert.Equal("Console:Diff:Absent", pair.TargetText);
    }

    [Fact]
    public void HistoryGrouping_ShouldGroupOnlyRowsInTheSamePhysicalTargetAndMutation()
    {
        var first = Row(LogicalPath.FromProperties("Nested", "A")) with { HistoryId = "a", MutationGroupId = "group" };
        var second = first with { HistoryId = "b", LogicalPath = LogicalPath.FromProperties("Nested", "B") };
        var other = second with { HistoryId = "c", TargetSourceKey = "managed-file" };
        var rows = ConfigurationHistoryDisplayGrouper.Collapse([first, second, other]);
        Assert.Equal(2, rows.Count);
        var collapsed = Assert.Single(rows, row => row.IsCollapsed);
        Assert.Equal("Nested", collapsed.DisplayPath.ToCanonicalString());
        Assert.Equal(2, collapsed.Rows.Count);
    }

    private static ConfigurationValueHistory Row(LogicalPath path) => new()
    {
        HistoryId = "history", DefinitionKey = UnifiedVersionPrivacyTestData.DefinitionKey, LogicalPath = path,
        TargetSourceKey = "monica:effective", MutationKind = ConfigurationMutationKind.Set,
        OldValue = ConfigurationStoredValue.FromJson("\"old-value\""), NewValue = ConfigurationStoredValue.FromJson("\"new-value\"")
    };
}
