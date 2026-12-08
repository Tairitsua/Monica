using Xunit;
using System.Text.Json.Nodes;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Support;
using Monica.Testing.Localization;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationValueVisibilityTests
{
    [Fact]
    public void EditorUsesOriginalValueWhileExportAndPreviewMaskSensitiveFields()
    {
        var localizer = new EchoStringLocalizer<ConfigurationUIResource>();
        var drafts = new ConfigurationJsonDraftService(null!, localizer, new(localizer));
        var schema = UnifiedVersionPrivacyTestData.Node("Root") with
        {
            NodeKind = ConfigurationNodeKind.Object,
            Children =
            [
                UnifiedVersionPrivacyTestData.Node("ConsumerOriginator"),
                UnifiedVersionPrivacyTestData.Node("Token") with { IsSensitive = true }
            ]
        };
        var definition = UnifiedVersionPrivacyTestData.Definition() with { Root = schema };
        const string json = """{"ConsumerOriginator":"ordinary-value","Token":"synthetic-secret"}""";
        var value = new ConfigurationEffectiveValue
        {
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = LogicalPath.Root,
            DisplayValue = json,
            IsSensitive = true
        };

        var editor = drafts.BuildEditorDocument(definition, schema, value, []);
        var exported = drafts.RedactForExport(JsonNode.Parse(json), schema, out var redactedPaths);
        var preview = ConfigurationJsonDisplayFormatter.Format(json, schema, "redacted");

        Assert.True(editor.CanAnalyze);
        Assert.Contains("ordinary-value", editor.Json);
        Assert.True(editor.Json.Contains("synthetic-secret", StringComparison.Ordinal));
        Assert.True(editor.BaselineJson!.Contains("synthetic-secret", StringComparison.Ordinal));
        Assert.False(exported!.ToJsonString().Contains("synthetic-secret", StringComparison.Ordinal));
        Assert.False(preview.Contains("synthetic-secret", StringComparison.Ordinal));
        Assert.NotEmpty(redactedPaths);
        Assert.True(schema.Children[1].IsSensitive);
        Assert.Equal(json, value.DisplayValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HistoryComparison_WhenDisclosureEnabled_ShouldRevealSensitiveAndUnavailableSchemaValues(bool definitionAvailable)
    {
        var definition = UnifiedVersionPrivacyTestData.Definition() with
        {
            Root = UnifiedVersionPrivacyTestData.Node("Root") with { IsSensitive = true }
        };
        var definitions = new Dictionary<string, ConfigurationDefinition>(StringComparer.OrdinalIgnoreCase);
        if (definitionAvailable) definitions.Add(definition.DefinitionKey, definition);
        var row = new ConfigurationValueHistory
        {
            HistoryId = "old-record",
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = LogicalPath.Root,
            SchemaVersion = 30,
            OldValue = ConfigurationStoredValue.FromJson("\"synthetic-before\""),
            NewValue = ConfigurationStoredValue.FromJson("\"synthetic-after\"")
        };

        var classification = ConfigurationUiSensitivity.ClassifyHistoryRow(row, definitions);
        if (definitionAvailable)
        {
            Assert.True(classification.IsSensitive);
            Assert.False(classification.IsSchemaRemovedField);
        }
        else
        {
            Assert.False(classification.IsSensitive);
            Assert.True(classification.IsSchemaRemovedField);
            Assert.True(classification.HasSchemaDrift);
        }

        var pair = ConfigurationUnifiedVersionJsonFormatter.FormatComparisonForDisplay(
            row.OldValue.Json, row.NewValue.Json, definitionAvailable ? definition : null,
            "sensitive", "hidden", "before", "after", revealSensitive: true, revealDrifted: true);

        Assert.Contains("synthetic-before", pair.OriginText);
        Assert.Contains("synthetic-after", pair.TargetText);
        Assert.False(pair.HasHiddenChanges);
        Assert.True(ConfigurationUiSensitivity.ClassifyPath(null, "Unknown.Path").IsSchemaRemovedField);
    }
}
