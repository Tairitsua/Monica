using Xunit;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationSensitiveDisplayTests
{
    [Fact]
    public void JsonDisplayFormatter_CaseInsensitiveMasking_NeverFakeMasksEmptyOrNull()
    {
        var gitNode = Node("Git", LogicalPath.FromProperties("Git"), ConfigurationNodeKind.Object) with
        {
            Children =
            [
                Node("Branch", LogicalPath.FromProperties("Git", "Branch"), ConfigurationNodeKind.Scalar),
                Node("Token", LogicalPath.FromProperties("Git", "Token"), ConfigurationNodeKind.Scalar) with { IsSensitive = true }
            ]
        };

        // Lowercase JSON property "token" matches schema "Token" case-insensitively.
        const string populated = """{"branch":"main","token":"ghp_live_secret"}""";
        var maskedJson = ConfigurationJsonDisplayFormatter.FormatWithMetadata(
            populated, gitNode, ConfigurationUiSensitivity.MASK_TEXT, showSensitiveValues: false, isAncestorSensitive: false, out var maskedHasSensitive);
        Assert.True(maskedHasSensitive);
        Assert.Contains("main", maskedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_live_secret", maskedJson, StringComparison.Ordinal);
        Assert.Contains(ConfigurationUiSensitivity.MASK_TEXT, maskedJson, StringComparison.Ordinal);

        var revealedJson = ConfigurationJsonDisplayFormatter.FormatWithMetadata(
            populated, gitNode, ConfigurationUiSensitivity.MASK_TEXT, showSensitiveValues: true, isAncestorSensitive: false, out var revealedHasSensitive);
        Assert.True(revealedHasSensitive);
        Assert.Contains("ghp_live_secret", revealedJson, StringComparison.Ordinal);

        // Empty string and null MUST NOT be fake-masked.
        const string emptyToken = """{"branch":"main","token":""}""";
        var emptyFormatted = ConfigurationJsonDisplayFormatter.FormatWithMetadata(
            emptyToken, gitNode, ConfigurationUiSensitivity.MASK_TEXT, showSensitiveValues: false, isAncestorSensitive: false, out var emptyHasSensitive);
        Assert.False(emptyHasSensitive);
        Assert.DoesNotContain(ConfigurationUiSensitivity.MASK_TEXT, emptyFormatted, StringComparison.Ordinal);

        const string nullToken = """{"branch":"main","token":null}""";
        var nullFormatted = ConfigurationJsonDisplayFormatter.FormatWithMetadata(
            nullToken, gitNode, ConfigurationUiSensitivity.MASK_TEXT, showSensitiveValues: false, isAncestorSensitive: false, out var nullHasSensitive);
        Assert.False(nullHasSensitive);
        Assert.DoesNotContain(ConfigurationUiSensitivity.MASK_TEXT, nullFormatted, StringComparison.Ordinal);
    }

    [Fact]
    public void JsonDisplayFormatter_SensitiveListAncestor_MasksAllFieldsInsideItems_AndSkipsEmptyArray()
    {
        var kafkaNode = Node("KafkaClusterConfigs", LogicalPath.FromProperties("KafkaClusterConfigs"), ConfigurationNodeKind.List) with
        {
            IsSensitive = true,
            ListTemplate = new()
            {
                ItemTemplate = Node("Cluster", LogicalPath.Root, ConfigurationNodeKind.Object) with
                {
                    Children =
                    [
                        Node("Name", LogicalPath.FromProperties("Name"), ConfigurationNodeKind.Scalar),
                        Node("Brokers", LogicalPath.FromProperties("Brokers"), ConfigurationNodeKind.Scalar)
                    ]
                }
            }
        };

        const string populated = """[{"name":"prod-kafka","brokers":"10.0.0.1:9092"}]""";
        var masked = ConfigurationJsonDisplayFormatter.FormatWithMetadata(
            populated, kafkaNode, ConfigurationUiSensitivity.MASK_TEXT, showSensitiveValues: false, isAncestorSensitive: false, out var hasSensitive);
        Assert.True(hasSensitive);
        Assert.DoesNotContain("prod-kafka", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("10.0.0.1:9092", masked, StringComparison.Ordinal);

        var revealed = ConfigurationJsonDisplayFormatter.FormatWithMetadata(
            populated, kafkaNode, ConfigurationUiSensitivity.MASK_TEXT, showSensitiveValues: true, isAncestorSensitive: false, out _);
        Assert.Contains("prod-kafka", revealed, StringComparison.Ordinal);
        Assert.Contains("10.0.0.1:9092", revealed, StringComparison.Ordinal);

        var emptyArray = ConfigurationJsonDisplayFormatter.FormatWithMetadata(
            "[]", kafkaNode, ConfigurationUiSensitivity.MASK_TEXT, showSensitiveValues: false, isAncestorSensitive: false, out var emptyHasSensitive);
        Assert.False(emptyHasSensitive);
        Assert.DoesNotContain(ConfigurationUiSensitivity.MASK_TEXT, emptyArray, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceFileFormatter_MasksStartupDefinitionCaseInsensitivelyWithCommentsAndRevealsOnDemand()
    {
        var startupDefinition = new ConfigurationDefinition
        {
            DefinitionKey = "Fips.OptionsAiModule",
            SectionPath = "OptionsAiModule",
            DisplayName = "AI Module",
            ClrTypeName = "OptionsAiModule",
            FromProject = "Test",
            Kind = ConfigurationKind.Startup,
            SchemaVersion = 1,
            SchemaHash = "startup-hash",
            Root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with
            {
                Children =
                [
                    Node("Git", LogicalPath.FromProperties("Git"), ConfigurationNodeKind.Object) with
                    {
                        Children =
                        [
                            Node("Branch", LogicalPath.FromProperties("Git", "Branch"), ConfigurationNodeKind.Scalar),
                            Node("Token", LogicalPath.FromProperties("Git", "Token"), ConfigurationNodeKind.Scalar) with { IsSensitive = true }
                        ]
                    }
                ]
            }
        };

        const string fileJson = """
        {
          // Startup section written in camelCase with trailing comma
          "optionsAiModule": {
            "git": {
              "branch": "release/2026",
              "token": "ghp_startup_secret",
            }
          }
        }
        """;

        var masked = ConfigurationJsonDisplayFormatter.FormatSourceFile(
            fileJson, [startupDefinition], ConfigurationUiSensitivity.MASK_TEXT, revealSensitive: false, out var maskedHasSensitive);
        Assert.True(maskedHasSensitive);
        Assert.Contains("release/2026", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("ghp_startup_secret", masked, StringComparison.Ordinal);
        Assert.Contains(ConfigurationUiSensitivity.MASK_TEXT, masked, StringComparison.Ordinal);

        var revealed = ConfigurationJsonDisplayFormatter.FormatSourceFile(
            fileJson, [startupDefinition], ConfigurationUiSensitivity.MASK_TEXT, revealSensitive: true, out var revealedHasSensitive);
        Assert.True(revealedHasSensitive);
        Assert.Contains("ghp_startup_secret", revealed, StringComparison.Ordinal);

        const string emptySecretFile = """{"optionsAiModule":{"git":{"branch":"main","token":""}}}""";
        var emptyResult = ConfigurationJsonDisplayFormatter.FormatSourceFile(
            emptySecretFile, [startupDefinition], ConfigurationUiSensitivity.MASK_TEXT, revealSensitive: false, out var emptyHasSensitive);
        Assert.False(emptyHasSensitive);
        Assert.DoesNotContain(ConfigurationUiSensitivity.MASK_TEXT, emptyResult, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceFileFormatter_WhenKeysContainColons_UsesFlattenedSchemaPaths()
    {
        var token = Node("Token", LogicalPath.FromProperties("Token"), ConfigurationNodeKind.Scalar) with { IsSensitive = true };
        var root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with
        {
            Children =
            [
                Node("Nested", LogicalPath.FromProperties("Nested"), ConfigurationNodeKind.Object) with
                {
                    Children = [token, Node("Label", LogicalPath.FromProperties("Label"), ConfigurationNodeKind.Scalar)]
                }
            ]
        };
        var definition = new ConfigurationDefinition
        {
            DefinitionKey = "sample.flat", SectionPath = "Outer:Section", DisplayName = "Flat",
            ClrTypeName = "Sample", FromProject = "Test", SchemaHash = "sample", Root = root
        };
        const string json = """{"outer:section":{"nested:token":"sample-value","nested:label":"visible"},"outer":{"section:nested:token":"second-value"}}""";
        var formatted = ConfigurationJsonDisplayFormatter.FormatSourceFile(
            json, [definition], ConfigurationUiSensitivity.MASK_TEXT, false, out var sensitive);
        Assert.True(sensitive);
        Assert.DoesNotContain("sample-value", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("second-value", formatted, StringComparison.Ordinal);
        Assert.Contains("visible", formatted, StringComparison.Ordinal);
        Assert.Equal(json, ConfigurationJsonDisplayFormatter.FormatSourceFile(
            json, [definition], ConfigurationUiSensitivity.MASK_TEXT, true, out _));
    }

    [Fact]
    public void StableIdentityPresentation_MasksOnlySensitiveKeysAndPreservesDistinctHistoryEntries()
    {
        var listPath = LogicalPath.FromProperties("Entries");
        var key = Node("Id", LogicalPath.FromProperties("Id"), ConfigurationNodeKind.Scalar) with { IsSensitive = true };
        var member = Node("Value", LogicalPath.FromProperties("Value"), ConfigurationNodeKind.Scalar);
        var item = Node("Item", LogicalPath.Root, ConfigurationNodeKind.Object) with { Children = [key, member] };
        var list = Node("Entries", listPath, ConfigurationNodeKind.List) with
        {
            ListTemplate = new() { ItemKeyPropertyName = "Id", ItemTemplate = item }
        };
        var root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with { Children = [list] };
        var definition = new ConfigurationDefinition
        {
            DefinitionKey = "sample.history", SectionPath = "EntriesSection", DisplayName = "Entries",
            ClrTypeName = "Sample", FromProject = "Test", SchemaHash = "sample", Root = root
        };
        LogicalPath Path(string id) => listPath.Append(new ListItemKeySegment(id)).Append(new PropertySegment("Value"));
        var first = Path("entry-one");
        var second = Path("entry-two");
        Assert.DoesNotContain("entry-one", ConfigurationUiSensitivity.DisplayPath(first, root), StringComparison.Ordinal);
        Assert.DoesNotContain("entry-one", ConfigurationUiSensitivity.DisplayProjectedPath("EntriesSection:Entries:entry-one:Value", first, root)!, StringComparison.Ordinal);
        Assert.Equal("entry-one", Assert.IsType<ListItemKeySegment>(first.Segments[1]).ItemKey);
        var publicRoot = root with
        {
            Children = [list with { ListTemplate = list.ListTemplate! with { ItemTemplate = item with { Children = [key with { IsSensitive = false }, member] } } }]
        };
        Assert.Equal(first.ToCanonicalString(), ConfigurationUiSensitivity.DisplayPath(first, publicRoot));

        ConfigurationValueHistory Row(string id, LogicalPath path, string value) => new()
        {
            HistoryId = id, DefinitionKey = definition.DefinitionKey, LogicalPath = path,
            SchemaVersion = definition.SchemaVersion, SchemaHash = definition.SchemaHash,
            ModifiedTime = DateTimeOffset.UnixEpoch, OldValue = ConfigurationStoredValue.FromJson("0"),
            NewValue = ConfigurationStoredValue.FromJson(value)
        };
        var definitions = new Dictionary<string, ConfigurationDefinition> { [definition.DefinitionKey] = definition };
        var pair = ConfigurationHistoryDiffSnapshotBuilder.BuildSchemaAwareComparison(
            [Row("first", first, "1"), Row("second", second, "2")], false, false,
            new Dictionary<string, ConfigurationStoredValue?>(), definitions, key => key, _ => "target",
            "MASK", "DRIFT", "BEFORE", "AFTER");
        Assert.True(pair.HasSensitiveContent);
        Assert.DoesNotContain("entry-one", pair.After, StringComparison.Ordinal);
        Assert.DoesNotContain("entry-two", pair.After, StringComparison.Ordinal);
        var entries = System.Text.Json.Nodes.JsonNode.Parse(pair.After)!["Entries"]!.AsObject();
        Assert.Equal(2, entries.Count);
        Assert.Equal(new[] { 1, 2 }, entries.Select(entry => entry.Value!["Value"]!.GetValue<int>()).Order());
    }

    [Fact]
    public void HistorySchemaAwareComparison_SeparatesSensitiveMaskingFromSchemaRemovedDrift()
    {
        var definition = new ConfigurationDefinition
        {
            DefinitionKey = "Sample.Security",
            SectionPath = "Security",
            DisplayName = "Security",
            ClrTypeName = "SecurityOptions",
            FromProject = "Test",
            SchemaVersion = 1,
            SchemaHash = "hash-current",
            Root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with
            {
                Children =
                [
                    Node("ApiKey", LogicalPath.FromProperties("ApiKey"), ConfigurationNodeKind.Scalar) with { IsSensitive = true },
                    Node("Endpoint", LogicalPath.FromProperties("Endpoint"), ConfigurationNodeKind.Scalar)
                ]
            }
        };
        var definitions = new Dictionary<string, ConfigurationDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            [definition.DefinitionKey] = definition
        };

        var sensitiveRow = new ConfigurationValueHistory
        {
            HistoryId = "h-1",
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = LogicalPath.FromProperties("ApiKey"),
            SchemaVersion = 1,
            SchemaHash = "hash-current",
            OldValue = ConfigurationStoredValue.FromJson("\"sk-before\""),
            NewValue = ConfigurationStoredValue.FromJson("\"sk-after\"")
        };
        var removedRow = new ConfigurationValueHistory
        {
            HistoryId = "h-2",
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = LogicalPath.FromProperties("RemovedLegacyField"),
            SchemaVersion = 1,
            SchemaHash = "hash-previous",
            OldValue = ConfigurationStoredValue.FromJson("\"legacy-before\""),
            NewValue = ConfigurationStoredValue.FromJson("\"legacy-after\"")
        };
        var sameVersionHashDriftRow = new ConfigurationValueHistory
        {
            HistoryId = "h-3",
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = LogicalPath.FromProperties("Endpoint"),
            SchemaVersion = 1,
            SchemaHash = "hash-previous",
            OldValue = ConfigurationStoredValue.FromJson("\"https://a\""),
            NewValue = ConfigurationStoredValue.FromJson("\"https://b\"")
        };

        var driftClass = ConfigurationUiSensitivity.ClassifyHistoryRow(sameVersionHashDriftRow, definitions);
        Assert.False(driftClass.IsSensitive);
        Assert.False(driftClass.IsSchemaRemovedField);
        Assert.True(driftClass.HasSchemaDrift);

        var rows = new[] { sensitiveRow, removedRow, sameVersionHashDriftRow };
        var current = new Dictionary<string, ConfigurationStoredValue?>();

        // Default: sensitive masked AND removed folded, ordinary visible.
        var defaultDiff = ConfigurationHistoryDiffSnapshotBuilder.BuildSchemaAwareComparison(
            rows, rollback: false, live: false, current, definitions,
            key => key, _ => "target", "SENSITIVE", "SCHEMA-REMOVED", "BEFORE-HIDDEN", "AFTER-HIDDEN",
            revealSensitive: false, revealDrifted: false);
        Assert.True(defaultDiff.HasSensitiveContent);
        Assert.True(defaultDiff.HasDriftedContent);
        Assert.DoesNotContain("sk-before", defaultDiff.Before, StringComparison.Ordinal);
        Assert.DoesNotContain("legacy-before", defaultDiff.Before, StringComparison.Ordinal);
        Assert.Contains("https://a", defaultDiff.Before, StringComparison.Ordinal);

        // Expand drifted ONLY: legacy-before appears, sk-before stays masked.
        var driftedOnlyDiff = ConfigurationHistoryDiffSnapshotBuilder.BuildSchemaAwareComparison(
            rows, rollback: false, live: false, current, definitions,
            key => key, _ => "target", "SENSITIVE", "SCHEMA-REMOVED", "BEFORE-HIDDEN", "AFTER-HIDDEN",
            revealSensitive: false, revealDrifted: true);
        Assert.Contains("legacy-before", driftedOnlyDiff.Before, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-before", driftedOnlyDiff.Before, StringComparison.Ordinal);

        // Reveal sensitive ONLY: sk-before appears, legacy-before stays folded.
        var sensitiveOnlyDiff = ConfigurationHistoryDiffSnapshotBuilder.BuildSchemaAwareComparison(
            rows, rollback: false, live: false, current, definitions,
            key => key, _ => "target", "SENSITIVE", "SCHEMA-REMOVED", "BEFORE-HIDDEN", "AFTER-HIDDEN",
            revealSensitive: true, revealDrifted: false);
        Assert.Contains("sk-before", sensitiveOnlyDiff.Before, StringComparison.Ordinal);
        Assert.DoesNotContain("legacy-before", sensitiveOnlyDiff.Before, StringComparison.Ordinal);
    }

    [Fact]
    public void UnifiedVersionFormatter_SeparatesSensitiveAndDriftedToggles_AndSkipsEmptySecrets()
    {
        var definition = new ConfigurationDefinition
        {
            DefinitionKey = "Sample.Versioned",
            SectionPath = "Versioned",
            DisplayName = "Versioned",
            ClrTypeName = "VersionedOptions",
            FromProject = "Test",
            SchemaVersion = 1,
            SchemaHash = "v1-hash",
            Root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with
            {
                Children =
                [
                    Node("ApiKey", LogicalPath.FromProperties("ApiKey"), ConfigurationNodeKind.Scalar) with { IsSensitive = true },
                    Node("EmptySecret", LogicalPath.FromProperties("EmptySecret"), ConfigurationNodeKind.Scalar) with { IsSensitive = true }
                ]
            }
        };

        const string origin = """{"ApiKey":"sk-1","EmptySecret":"","RemovedField":"old-removed"}""";
        const string target = """{"ApiKey":"sk-2","EmptySecret":"","RemovedField":"new-removed"}""";

        var defaultPair = ConfigurationUnifiedVersionJsonFormatter.FormatComparisonForDisplay(
            origin, target, definition, "SENSITIVE", "REMOVED", "BEFORE", "AFTER",
            revealSensitive: false, revealDrifted: false);
        Assert.True(defaultPair.HasSensitiveFields);
        Assert.True(defaultPair.HasDriftedFields);
        Assert.DoesNotContain("sk-1", defaultPair.OriginText, StringComparison.Ordinal);
        Assert.DoesNotContain("old-removed", defaultPair.OriginText, StringComparison.Ordinal);
        Assert.Contains("\"EmptySecret\": \"\"", defaultPair.OriginText, StringComparison.Ordinal);

        var driftedOnly = ConfigurationUnifiedVersionJsonFormatter.FormatComparisonForDisplay(
            origin, target, definition, "SENSITIVE", "REMOVED", "BEFORE", "AFTER",
            revealSensitive: false, revealDrifted: true);
        Assert.Contains("old-removed", driftedOnly.OriginText, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-1", driftedOnly.OriginText, StringComparison.Ordinal);

        var sensitiveOnly = ConfigurationUnifiedVersionJsonFormatter.FormatComparisonForDisplay(
            origin, target, definition, "SENSITIVE", "REMOVED", "BEFORE", "AFTER",
            revealSensitive: true, revealDrifted: false);
        Assert.Contains("sk-1", sensitiveOnly.OriginText, StringComparison.Ordinal);
        Assert.DoesNotContain("old-removed", sensitiveOnly.OriginText, StringComparison.Ordinal);
    }

    [Fact]
    public void DebugValueRedactor_DoesNotFakeMaskEmptySensitiveEntry()
    {
        var emptySecret = new ConfigurationDebugEntry("Ai:ApiKey", string.Empty, null, "ai", true);
        var line = ConfigurationDebugValueRedactor.FromEntry(emptySecret, 0);

        Assert.False(line.IsSensitive);
        Assert.DoesNotContain("••", line.GetDisplayText(false), StringComparison.Ordinal);
    }

    [Fact]
    public void UiSensitivity_UnwrapStoredValueAndEmptyChecks_NeverFakeMaskNullEmptyStringOrEmptyContainers()
    {
        Assert.Null(ConfigurationUiSensitivity.UnwrapStoredValueForDisplay(null));
        Assert.Null(ConfigurationUiSensitivity.UnwrapStoredValueForDisplay(ConfigurationStoredValue.Null));
        Assert.Null(ConfigurationUiSensitivity.UnwrapStoredValueForDisplay(ConfigurationStoredValue.FromJson("null")));
        Assert.Equal(string.Empty, ConfigurationUiSensitivity.UnwrapStoredValueForDisplay(ConfigurationStoredValue.FromJson("\"\"")));
        Assert.Equal("sk-live-123", ConfigurationUiSensitivity.UnwrapStoredValueForDisplay(ConfigurationStoredValue.FromJson("\"sk-live-123\"")));
        Assert.Equal("[]", ConfigurationUiSensitivity.UnwrapStoredValueForDisplay(ConfigurationStoredValue.FromJson("[]")));
        Assert.Equal("{}", ConfigurationUiSensitivity.UnwrapStoredValueForDisplay(ConfigurationStoredValue.FromJson("{}")));

        Assert.False(ConfigurationUiSensitivity.HasNonEmptyStoredValue(null));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyStoredValue(ConfigurationStoredValue.Null));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyStoredValue(ConfigurationStoredValue.FromJson("null")));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyStoredValue(ConfigurationStoredValue.FromJson("\"\"")));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyStoredValue(ConfigurationStoredValue.FromJson("[]")));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyStoredValue(ConfigurationStoredValue.FromJson("{}")));
        Assert.True(ConfigurationUiSensitivity.HasNonEmptyStoredValue(ConfigurationStoredValue.FromJson("\"sk-live-123\"")));
        Assert.True(ConfigurationUiSensitivity.HasNonEmptyStoredValue(ConfigurationStoredValue.FromJson("[\"sk-1\"]")));
        Assert.True(ConfigurationUiSensitivity.HasNonEmptyStoredValue(ConfigurationStoredValue.FromJson("{\"ApiKey\":\"sk-1\"}")));
        Assert.True(ConfigurationUiSensitivity.HasNonEmptyStoredValue(ConfigurationStoredValue.FromJson("42")));

        Assert.False(ConfigurationUiSensitivity.HasNonEmptyDisplayValue(null));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyDisplayValue(""));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyDisplayValue("   "));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyDisplayValue("null"));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyDisplayValue("\"\""));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyDisplayValue("[]"));
        Assert.False(ConfigurationUiSensitivity.HasNonEmptyDisplayValue("{}"));
        Assert.True(ConfigurationUiSensitivity.HasNonEmptyDisplayValue("sk-live-123"));
        Assert.True(ConfigurationUiSensitivity.HasNonEmptyDisplayValue("[{\"ApiKey\":\"sk-1\"}]"));
    }

    [Fact]
    public void UiSensitivity_IsValueSensitive_DetectsContainerSubtreeEvenWhenEffectiveFlagIsFalse()
    {
        var definition = new ConfigurationDefinition
        {
            DefinitionKey = "Fips.OptionsAiModule",
            SectionPath = "OptionsAiModule",
            DisplayName = "AI Module",
            ClrTypeName = "OptionsAiModule",
            FromProject = "Test",
            SchemaVersion = 1,
            SchemaHash = "ai-hash",
            Root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with
            {
                Children =
                [
                    Node("Git", LogicalPath.FromProperties("Git"), ConfigurationNodeKind.Object) with
                    {
                        Children =
                        [
                            Node("Branch", LogicalPath.FromProperties("Git", "Branch"), ConfigurationNodeKind.Scalar),
                            Node("Token", LogicalPath.FromProperties("Git", "Token"), ConfigurationNodeKind.Scalar) with { IsSensitive = true }
                        ]
                    },
                    Node("PublicName", LogicalPath.FromProperties("PublicName"), ConfigurationNodeKind.Scalar)
                ]
            }
        };

        // Phase 1 Core sets IsSensitive = false on container values that only have sensitive descendants.
        var gitValue = new ConfigurationEffectiveValue
        {
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = LogicalPath.FromProperties("Git"),
            DisplayValue = """{"Branch":"main","Token":"ghp_secret"}""",
            IsSensitive = false
        };
        var publicValue = new ConfigurationEffectiveValue
        {
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = LogicalPath.FromProperties("PublicName"),
            DisplayValue = "monica",
            IsSensitive = false
        };

        Assert.True(ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(definition.Root, gitValue.LogicalPath));
        Assert.False(ConfigurationUiSensitivity.IsSensitivePath(definition.Root, gitValue.LogicalPath));
        Assert.False(ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(definition.Root, publicValue.LogicalPath));
        // Case-insensitive path lookup also detects sensitive subtrees.
        Assert.True(ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(definition.Root, LogicalPath.FromProperties("git")));
        Assert.True(ConfigurationUiSensitivity.IsSensitivePath(definition.Root, LogicalPath.FromProperties("git", "token")));
    }

    [Fact]
    public void ComplexDraftDiff_SensitiveObjectContainer_EmitsPerMemberPatchesInsteadOfWholeObject()
    {
        var gitNode = Node("Git", LogicalPath.FromProperties("Git"), ConfigurationNodeKind.Object) with
        {
            IsSensitive = true,
            Children =
            [
                Node("Branch", LogicalPath.FromProperties("Git", "Branch"), ConfigurationNodeKind.Scalar),
                Node("Token", LogicalPath.FromProperties("Git", "Token"), ConfigurationNodeKind.Scalar) with { IsSensitive = true }
            ]
        };

        var original = System.Text.Json.Nodes.JsonNode.Parse("""{"Branch":"main","Token":"ghp_old"}""");
        var draft = System.Text.Json.Nodes.JsonNode.Parse("""{"Branch":"release/2026","Token":"ghp_old"}""");

        var patches = ConfigurationComplexDraftDiff.Compare(gitNode, original, draft);
        var patch = Assert.Single(patches);
        Assert.Equal(LogicalPath.FromProperties("Git", "Branch"), patch.Path);
        Assert.Equal(ConfigurationMutationKind.Set, patch.Kind);
        Assert.Equal("release/2026", patch.After.Json!.GetValue<string>());
    }

    private static ConfigurationNodeDefinition Node(string name, LogicalPath path, ConfigurationNodeKind kind) => new()
    {
        NodeKey = name,
        Name = name,
        RelativePath = path,
        ClrTypeName = kind == ConfigurationNodeKind.Scalar ? "System.String" : "System.Object",
        NodeKind = kind,
        ValueKind = kind == ConfigurationNodeKind.Scalar ? ConfigurationValueKind.String : ConfigurationValueKind.Json
    };
}
