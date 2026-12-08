using Xunit;
using Monica.Configuration.UI.Support;
using Monica.UI.UIDiffHighlight.Models;

namespace Test.Monica.Configuration.UI.Components;

public class ConfigurationJsonComparisonTests
{
    [Fact]
    public void Locates_changed_array_element_by_document_position_even_when_leaf_names_repeat()
    {
        const string before = """{"region/name":{"west":[{"delay":7},{"delay":8}]},"other":{"delay":8}}""";
        const string after = """{"other":{"delay":8},"region/name":{"west":[{"delay":7},{"delay":9}]}}""";

        var comparison = ConfigurationJsonComparison.Create(before, after);

        var change = Assert.Single(comparison.Changes).Target;
        Assert.Equal("$/region~1name/west/1/delay", change.Path);
        Assert.Equal("region/name.west[1].delay", change.Label);
        Assert.Equal(EDiffLineType.Modified, change.Kind);
        var oldLine = Assert.IsType<DiffSourceLines>(change.OriginalLines);
        var newLine = Assert.IsType<DiffSourceLines>(change.UpdatedLines);
        Assert.Equal("\"delay\": 8", comparison.Original.Split('\n')[oldLine.Start - 1].Trim());
        Assert.Equal("\"delay\": 9", comparison.Updated.Split('\n')[newLine.Start - 1].Trim());
        Assert.True(newLine.Start > 5);
    }

    [Fact]
    public void Distinguishes_json_null_from_an_absent_property()
    {
        var comparison = ConfigurationJsonComparison.Create("""{"obsolete":null}""", """{"new":null}""");

        var removed = comparison.Changes.Single(change => change.Target.Path == "$/obsolete");
        Assert.Equal("null", removed.Before);
        Assert.Equal(new DiffSourceLines(2, 2), removed.Target.OriginalLines);
        Assert.Null(removed.Target.UpdatedLines);

        var added = comparison.Changes.Single(change => change.Target.Path == "$/new");
        Assert.Equal("null", added.After);
        Assert.Null(added.Target.OriginalLines);
        Assert.Equal(new DiffSourceLines(2, 2), added.Target.UpdatedLines);
    }
}
