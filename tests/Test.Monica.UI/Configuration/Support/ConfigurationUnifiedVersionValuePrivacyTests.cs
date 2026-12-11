using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationUnifiedVersionValuePrivacyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Comparison_WhenOneRawDocumentIsAbsent_ShouldDistinguishAbsenceFromJsonNull(bool removed)
    {
        var pair = ConfigurationJsonDisplayFormatter.Compare(
            removed ? "null" : null, removed ? null : "null", UnifiedVersionPrivacyTestData.Definition().Root, "absent");
        Assert.Equal(removed ? "null" : "absent", pair.OriginText);
        Assert.Equal(removed ? "absent" : "null", pair.TargetText);
    }

    [Fact]
    public void Comparison_WhenCurrentSchemaHasSensitiveFields_ShouldMaskKnownValuesOnly()
    {
        var definition = UnifiedVersionPrivacyTestData.Definition();
        var root = definition.Root with
        {
            Children = [UnifiedVersionPrivacyTestData.Node("Value") with { IsSensitive = true }, UnifiedVersionPrivacyTestData.Node("Public")]
        };
        var pair = ConfigurationJsonDisplayFormatter.Compare(
            """{"Value":"old secret","Public":"visible","FormerField":"historical"}""",
            """{"Value":"new secret","Public":"changed","FormerField":"historical"}""", root, "absent");
        Assert.DoesNotContain("old secret", pair.OriginText);
        Assert.DoesNotContain("new secret", pair.TargetText);
        Assert.Contains("historical", pair.OriginText);
        Assert.Contains("changed", pair.TargetText);
        Assert.True(pair.HasHiddenChanges);
        Assert.True(pair.HasSensitiveFields);
    }

    [Fact]
    public void Comparison_WhenDefinitionIsUnavailable_ShouldRenderArchivedRawValues()
    {
        var pair = ConfigurationJsonDisplayFormatter.Compare("""{"Value":"before-marker"}""",
            """{"Value":"after-marker"}""", null, "absent");
        Assert.Contains("before-marker", pair.OriginText);
        Assert.Contains("after-marker", pair.TargetText);
        Assert.False(pair.HasSensitiveFields);
    }
}

internal static class UnifiedVersionPrivacyTestData
{
    internal const string DefinitionKey = " owner:opaque/config?revision=1#id%25 ";
    internal static ConfigurationUnifiedVersionComparison Comparison(string origin = "{\"Value\":\"before-marker\"}",
        string target = "{\"Value\":\"after-marker\"}", long originVersion = 1, long targetVersion = 2) => new()
    {
        Origin = new() { Summary = new() { Version = originVersion }, Definitions = [Document(origin)] },
        Target = new() { Summary = new() { Version = targetVersion }, Definitions = [Document(target)] },
        Changes = [new() { DefinitionKey = DefinitionKey, DisplayName = "Review", OriginJson = origin, TargetJson = target,
            ChangeKind = ConfigurationUnifiedVersionDefinitionChangeKind.Modified }]
    };

    internal static ConfigurationUnifiedVersionDefinitionSnapshot Document(string json) => new()
    {
        DefinitionKey = DefinitionKey, DisplayName = "Review", TargetSourceKey = "monica:effective", RawJson = json
    };

    internal static ConfigurationDefinition Definition() => new()
    {
        DefinitionKey = DefinitionKey, DisplayName = "Review", SectionPath = "Review", ClrTypeName = "ReviewOptions",
        FromProject = "Review", SchemaHash = "schema", SchemaVersion = 1,
        Root = Node("Root") with { NodeKind = ConfigurationNodeKind.Object, Children = [Node("Value")] }
    };

    internal static ConfigurationNodeDefinition Node(string name) => new()
    {
        Name = name, NodeKey = name, RelativePath = name == "Root" ? LogicalPath.Root : LogicalPath.FromProperties(name),
        ClrTypeName = "System.String", NodeKind = ConfigurationNodeKind.Scalar, ValueKind = ConfigurationValueKind.String
    };
}
