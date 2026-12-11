using System.Text.Json.Nodes;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Testing.Localization;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationTargetDraftTests
{
    private readonly ConfigurationJsonDraftService _drafts = new(new EchoStringLocalizer<ConfigurationUIResource>());

    [Fact]
    public void EditingRawTargets_ShouldCarryOnlyTheActualWriteTargetVersionAndChangedPaths()
    {
        var state = State("""{"Value":"stored","Secret":"original"}""") with
        {
            EffectiveValues = [new() { DefinitionKey = "drafts", LogicalPath = LogicalPath.FromProperties("Value"), DisplayValue = "environment override" }]
        };
        var result = _drafts.Analyze(state, state.Definition.Root, """{"Value":"changed","Secret":"original"}""");
        var change = Assert.Single(result.Changes);
        Assert.Equal("Value", change.LogicalPath.ToCanonicalString());
        Assert.Equal("\"stored\"", change.OriginalValue!.Json);
        var command = change.ToCommand();
        Assert.Equal(7, command.ExpectedVersion);
        Assert.Null(command.ExpectedRevision);
        Assert.Equal("\"changed\"", command.Value.Json);
    }

    [Fact]
    public void FileDraft_ShouldKeepObservedRevisionAcrossDefinitionsSharingTheFile()
    {
        var state = State("""{"Value":"old"}""") with
        {
            WriteTargetKind = ConfigurationMutationTargetKind.ManagedJsonFile,
            TargetSourceKey = "mounted-json", TargetRevision = "first", EffectiveValueVersion = null
        };
        var store = new ConfigurationStateStore();
        var first = Assert.Single(_drafts.Analyze(state, state.Definition.Root, """{"Value":"new"}""").Changes);
        store.Stage(first);
        var second = first with { DefinitionKey = "second-definition", ExpectedRevision = "new revision" };
        store.Stage(second);
        Assert.All(store.GetPending(), change =>
        {
            Assert.Null(change.ToCommand().ExpectedVersion);
            Assert.Equal("first", change.ToCommand().ExpectedRevision);
        });
    }

    [Fact]
    public void JsonDraft_WhenSubmittedFragmentHasUnknownFields_ShouldPassThemToRuntimeValidation()
    {
        var state = State("""{"Value":"stored"}""");
        var result = _drafts.Analyze(state, state.Definition.Root, """{"Value":"stored","Typo":true}""");
        var change = Assert.Single(result.Changes);
        Assert.Equal(LogicalPath.Root, change.LogicalPath);
        Assert.Contains("Typo", change.Value.Json);
    }

    [Fact]
    public void SharePackImport_ShouldPreserveRedactedValuesAndOnlyStageSuppliedPaths()
    {
        var state = State("""{"Value":"old","Secret":"private"}""");
        var report = _drafts.AnalyzeImport(state, new ConfigurationExportDefinition
        {
            DefinitionKey = state.Definition.DefinitionKey, DisplayName = "Review",
            Value = JsonNode.Parse("""{"Value":"new","Secret":null}"""),
            RedactedPaths = ["Secret"]
        }, includeSensitive: false);
        var change = Assert.Single(report.Changes);
        Assert.Equal("Value", change.LogicalPath.ToCanonicalString());
        Assert.Single(report.Diagnostics);
        var draft = ConfigurationPendingValueDocumentBuilder.Apply(state.Definition.Root, state.Definition.DefinitionKey, state.TargetJson, report.Changes);
        Assert.Equal("private", draft.Json!["Secret"]!.GetValue<string>());
        Assert.Equal("new", draft.Json["Value"]!.GetValue<string>());
    }

    [Fact]
    public void JsonDraft_WithExplicitNull_ShouldNotConfuseItWithAnAbsentProperty()
    {
        var state = State("{}");
        var result = _drafts.Analyze(state, state.Definition.Root, """{"Value":null}""");
        var change = Assert.Single(result.Changes);
        Assert.Equal(ConfigurationMutationKind.Set, change.MutationKind);
        Assert.Equal("null", change.Value.Json);
        Assert.Null(change.OriginalValue);
        var document = Assert.IsType<JsonObject>(ConfigurationPendingValueDocumentBuilder.Apply(state.Definition.Root,
            state.Definition.DefinitionKey, state.TargetJson, [change]).Json);
        Assert.True(document.ContainsKey("Value"));
        Assert.Null(document["Value"]);
    }

    [Fact]
    public void KeyedListReorder_ShouldStageWholeCollectionSoOrderIsPreserved()
    {
        var list = UnifiedVersionPrivacyTestData.Node("Items") with
        {
            NodeKind = ConfigurationNodeKind.List,
            ListTemplate = new()
            {
                ItemKeyPropertyName = "Key",
                ItemTemplate = UnifiedVersionPrivacyTestData.Node("Item") with
                {
                    NodeKind = ConfigurationNodeKind.Object, Children = [UnifiedVersionPrivacyTestData.Node("Key")]
                }
            }
        };
        var patches = ConfigurationComplexDraftDiff.Compare(list, JsonNode.Parse("""[{"Key":"a"},{"Key":"b"}]"""),
            JsonNode.Parse("""[{"Key":"b"},{"Key":"a"}]"""));
        var patch = Assert.Single(patches);
        Assert.Equal(list.RelativePath, patch.Path);
        Assert.Equal(ConfigurationMutationKind.Set, patch.Kind);
        Assert.Equal("b", patch.After.Json![0]!["Key"]!.GetValue<string>());
    }

    private static ConfigurationDefinitionState State(string? json)
    {
        var definition = UnifiedVersionPrivacyTestData.Definition() with { DefinitionKey = "drafts" };
        return new()
        {
            Definition = definition with
            {
                Root = definition.Root with { Children = [UnifiedVersionPrivacyTestData.Node("Value"),
                    UnifiedVersionPrivacyTestData.Node("Secret") with { IsSensitive = true }] }
            },
            TargetJson = json, WriteTargetKind = ConfigurationMutationTargetKind.MonicaEffectiveStore,
            TargetSourceKey = "monica:effective", EffectiveValueVersion = 7
        };
    }
}
