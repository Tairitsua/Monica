using Xunit;
using System.Text.Json.Nodes;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationComplexDraftDiffTests
{
    [Fact]
    public void CancelledAdditionsLeaveOnlyTheRemovalOfAnEffectiveEntry()
    {
        var scope = Profiles();
        var effective = JsonNode.Parse("""{"east":{"DelayMs":200},"west":{"DelayMs":400}}""");
        var openingDraft = JsonNode.Parse("""{"east":{"DelayMs":200},"west":{"DelayMs":400},"1124":{"DelayMs":0},"324234":{"DelayMs":0}}""");
        var draft = JsonNode.Parse("""{"east":{"DelayMs":200}}""");

        Assert.Equal(2, ConfigurationComplexDraftDiff.Compare(scope, effective, openingDraft).Count);
        var patch = Assert.Single(ConfigurationComplexDraftDiff.Compare(scope, effective, draft));
        Assert.Equal("Profiles[$west]", patch.Path.ToCanonicalString());
        Assert.Equal(ConfigurationMutationKind.Remove, patch.Kind);
        Assert.Equal(400, patch.Before.Json!["DelayMs"]!.GetValue<int>());
        Assert.False(patch.After.Exists);
    }

    [Fact]
    public void ExplicitNullAndMissingEntriesHaveDifferentPatches()
    {
        var scope = Profiles();
        var patches = ConfigurationComplexDraftDiff.Compare(scope, JsonNode.Parse("""{"retired":null}"""),
            JsonNode.Parse("""{"new":null}"""));

        Assert.Collection(patches, added =>
        {
            Assert.Equal("Profiles[$new]", added.Path.ToCanonicalString());
            Assert.Equal(ConfigurationMutationKind.Set, added.Kind);
            Assert.Equal(new ConfigurationDraftValue(true, null), added.After);
        }, removed =>
        {
            Assert.Equal("Profiles[$retired]", removed.Path.ToCanonicalString());
            Assert.Equal(ConfigurationMutationKind.Remove, removed.Kind);
            Assert.Equal(new ConfigurationDraftValue(true, null), removed.Before);
        });
    }

    private static ConfigurationNodeDefinition Profiles() => UnifiedVersionPrivacyTestData.Node("Profiles") with
    {
        NodeKind = ConfigurationNodeKind.Dictionary,
        RelativePath = LogicalPath.FromProperties("Profiles"),
        DictionaryTemplate = new()
        {
            KeyClrTypeName = "System.String",
            ValueTemplate = UnifiedVersionPrivacyTestData.Node("Profile") with
            {
                NodeKind = ConfigurationNodeKind.Object,
                Children =
                [
                    UnifiedVersionPrivacyTestData.Node("DelayMs") with
                    {
                        ClrTypeName = "System.Int32",
                        ValueKind = ConfigurationValueKind.Integer
                    }
                ]
            }
        }
    };
}
