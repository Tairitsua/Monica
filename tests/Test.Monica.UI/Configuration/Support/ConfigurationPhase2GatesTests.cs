using Xunit;
using System.Text.Json.Nodes;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.Core.Results;
using Monica.Testing.Localization;
using NSubstitute;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationPhase2GatesTests
{
    private static readonly EchoStringLocalizer<ConfigurationUIResource> Localizer = new();

    #region Gate 1 — Concurrent Secret Rotation & Paired Concurrency Tokens

    [Fact]
    public void Gate1_ReviewCommands_ForwardsFrozenSchemaHashAndRevision_AndRejectsMissingOrDrifted()
    {
        var definition = CreateAiProvidersDefinition(schemaVersion: 1, schemaHash: "hash-v1");
        var externalSource = JsonFileSource("file:local", "appsettings.Local.json", isWritable: true);

        var validExternal = CreatePendingChange(definition, LogicalPath.FromProperties("OpenAIProviders"), """[{"Url":"https://new","ApiKey":"sk-1"}]""")
            .WithTarget(definition, externalSource, effectiveStoreVersion: 2, expectedSourceRevision: "rev-001");

        var built = ConfigurationReviewCommands.BuildCommands([validExternal], "missing-src", "missing-rev", "drifted");
        Assert.False(built.IsFailure());
        var command = Assert.Single(built.Data!);
        Assert.Equal("hash-v1", command.ExpectedSchemaHash);
        var extTarget = Assert.IsType<ConfigurationExternalSourceMutationTarget>(command.Target);
        Assert.Equal("file:local", extTarget.SourceKey);
        Assert.Equal("rev-001", extTarget.ExpectedRevision);

        var missingRevision = validExternal with { ExpectedSourceRevision = null };
        var missingResult = ConfigurationReviewCommands.BuildCommands([missingRevision], "missing-src", "missing-rev", "drifted");
        Assert.True(missingResult.IsFailure());
        Assert.Equal("missing-rev", missingResult.Message);

        var drifted = validExternal with { IsBaselineDrifted = true };
        var driftedResult = ConfigurationReviewCommands.BuildCommands([drifted], "missing-src", "missing-rev", "drifted");
        Assert.True(driftedResult.IsFailure());
        Assert.Equal("drifted", driftedResult.Message);
    }

    [Fact]
    public void Gate1_ReconcileWithSnapshot_WhenPeerRotatedSecret_MarksDriftedWithoutAdvancingTokens()
    {
        var definition = CreateAiProvidersDefinition(schemaVersion: 1, schemaHash: "hash-v1");
        var writableFile = JsonFileSource("file:local", "appsettings.Local.json", isWritable: true);
        const string originalList = """[{"Url":"https://old","ApiKey":"sk-old"}]""";
        const string userAUrlEdit = """[{"Url":"https://new-a","ApiKey":"sk-old"}]""";
        const string peerBRotated = """[{"Url":"https://old","ApiKey":"sk-rotated-by-b"}]""";

        var draftA = CreatePendingChange(definition, LogicalPath.FromProperties("OpenAIProviders"), userAUrlEdit, originalList)
            .WithTarget(definition, writableFile, effectiveStoreVersion: 1, expectedSourceRevision: "rev-1");

        var latestSnapshot = BuildRootSnapshot(
            definition,
            $$"""{"Models":["gpt-4o"],"OpenAIProviders":{{peerBRotated}}}""",
            persistedVersion: 2,
            values:
            [
                ScopeValue(definition, LogicalPath.FromProperties("OpenAIProviders"), peerBRotated, writableFile)
            ],
            fileRevisions: new Dictionary<string, string> { [writableFile.SourceKey] = "rev-2" });

        Assert.True(ConfigurationPendingBaselineVerifier.IsDrifted(draftA, latestSnapshot));

        var reconciled = draftA.ReconcileWithSnapshot(latestSnapshot, Localizer);
        Assert.NotNull(reconciled);
        Assert.True(reconciled!.IsBaselineDrifted);
        Assert.Equal("rev-1", reconciled.ExpectedSourceRevision);
        Assert.Equal(originalList, reconciled.OriginalValue!.Json);

        var buildResult = ConfigurationReviewCommands.BuildCommands([reconciled], "missing-src", "missing-rev", "drifted");
        Assert.True(buildResult.IsFailure());
        Assert.Equal("drifted", buildResult.Message);
    }

    [Fact]
    public void Gate1_ReconcileWithSnapshot_WhenSameSchemaVersionHasNewHash_MarksDriftedWithoutAdvancingTokens()
    {
        var oldDefinition = CreateAiProvidersDefinition(schemaVersion: 1, schemaHash: "hash-v1");
        var newDefinition = CreateAiProvidersDefinition(schemaVersion: 1, schemaHash: "hash-v1-reordered");
        const string originalList = """[{"Url":"https://old","ApiKey":"sk-old"}]""";
        const string updatedList = """[{"Url":"https://new","ApiKey":"sk-old"}]""";

        var draft = CreatePendingChange(oldDefinition, LogicalPath.FromProperties("OpenAIProviders"), updatedList, originalList)
            .WithTarget(oldDefinition, source: null, effectiveStoreVersion: 1, expectedSourceRevision: null);

        var latestSnapshot = BuildRootSnapshot(
            newDefinition,
            $$"""{"Models":["gpt-4o"],"OpenAIProviders":{{originalList}}}""",
            persistedVersion: 2,
            values:
            [
                ScopeValue(newDefinition, LogicalPath.FromProperties("OpenAIProviders"), originalList, source: null)
            ]);

        Assert.True(ConfigurationPendingBaselineVerifier.IsDrifted(draft, latestSnapshot));
        var reconciled = draft.ReconcileWithSnapshot(latestSnapshot, Localizer);
        Assert.NotNull(reconciled);
        Assert.True(reconciled!.IsBaselineDrifted);
        Assert.Equal(1, reconciled.ExpectedValueVersion);
        Assert.Equal("hash-v1", reconciled.ExpectedSchemaHash);
    }

    [Fact]
    public void Gate1_ReconcileWithSnapshot_DropsConvergedDraft_AndAdvancesUnchangedBaselineTokens()
    {
        var definition = CreateAiProvidersDefinition(schemaVersion: 1, schemaHash: "hash-v1");
        var writableFile = JsonFileSource("file:local", "appsettings.Local.json", isWritable: true);
        const string originalList = """[{"Url":"https://old","ApiKey":"sk-old"}]""";
        const string targetList = """[{"Url":"https://new","ApiKey":"sk-old"}]""";

        var draft = CreatePendingChange(definition, LogicalPath.FromProperties("OpenAIProviders"), targetList, originalList)
            .WithTarget(definition, writableFile, effectiveStoreVersion: 1, expectedSourceRevision: "rev-1");

        // Unrelated revision bump while original value, schema hash, and ownership still match -> safe refresh.
        var unchangedOriginalSnapshot = BuildRootSnapshot(
            definition,
            $$"""{"Models":["gpt-4.1"],"OpenAIProviders":{{originalList}}}""",
            persistedVersion: 2,
            values:
            [
                ScopeValue(definition, LogicalPath.FromProperties("OpenAIProviders"), originalList, writableFile)
            ],
            fileRevisions: new Dictionary<string, string> { [writableFile.SourceKey] = "rev-2" });

        // Before explicit refresh, reopening an editor sees revision drift and blocks silent overlay.
        Assert.True(ConfigurationPendingBaselineVerifier.IsDrifted(draft, unchangedOriginalSnapshot));

        var refreshed = draft.ReconcileWithSnapshot(unchangedOriginalSnapshot, Localizer);
        Assert.NotNull(refreshed);
        Assert.False(refreshed!.IsBaselineDrifted);
        Assert.Equal("rev-2", refreshed.ExpectedSourceRevision);
        Assert.False(ConfigurationPendingBaselineVerifier.IsDrifted(refreshed, unchangedOriginalSnapshot));

        // Remote already converged to targetList -> draft dropped cleanly.
        var convergedSnapshot = BuildRootSnapshot(
            definition,
            $$"""{"Models":["gpt-4.1"],"OpenAIProviders":{{targetList}}}""",
            persistedVersion: 3,
            values:
            [
                ScopeValue(definition, LogicalPath.FromProperties("OpenAIProviders"), targetList, writableFile)
            ],
            fileRevisions: new Dictionary<string, string> { [writableFile.SourceKey] = "rev-3" });

        Assert.Null(refreshed.ReconcileWithSnapshot(convergedSnapshot, Localizer));
    }

    #endregion

    #region Gate 2 — Empty Sub-Container Source Ownership & Mixed Source Protection

    [Fact]
    public void Gate2_DefinitionJson_ReadOnlyEmptyListWithWritableSibling_BlocksSecretAdditionInsteadOfMisrouting()
    {
        var definition = CreateAiProvidersDefinition();
        var readOnlyFile = JsonFileSource("file:base", "appsettings.json", isWritable: false);
        var writableFile = JsonFileSource("file:local", "appsettings.Local.json", isWritable: true);
        const string baselineJson = """{"Models":["gpt-4o"],"OpenAIProviders":[]}""";
        const string incomingJson = """{"Models":["gpt-4.1"],"OpenAIProviders":[{"Url":"https://api.example.test","ApiKey":"sk-new-secret"}]}""";

        var snapshot = BuildRootSnapshot(
            definition,
            baselineJson,
            persistedVersion: null,
            values:
            [
                ScopeValue(definition, LogicalPath.FromProperties("Models"), """["gpt-4o"]""", writableFile),
                ScopeValue(definition, LogicalPath.FromProperties("OpenAIProviders"), "[]", readOnlyFile)
            ],
            fileRevisions: new Dictionary<string, string>
            {
                [readOnlyFile.SourceKey] = "rev-base",
                [writableFile.SourceKey] = "rev-local"
            });

        var service = CreateDraftService();
        var result = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = definition.Root,
            EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot,
            Json = incomingJson
        });

        Assert.True(result.AnalysisCompleted);
        // OpenAIProviders must be blocked by read-only ownership rather than falling back to Monica store or appsettings.Local.json.
        Assert.DoesNotContain(result.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("OpenAIProviders")));
        var blocked = Assert.Single(result.ValidationIssues, issue => issue.LogicalPath.Equals(LogicalPath.FromProperties("OpenAIProviders")));
        Assert.Contains("appsettings.json", blocked.ValidationError, StringComparison.Ordinal);

        // Sibling Models still stages cleanly to its writable file with paired ExpectedSourceRevision.
        var modelsChange = Assert.Single(result.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("Models")));
        Assert.Equal(ConfigurationMutationTargetKind.ExternalConfigurationSource, modelsChange.TargetKind);
        Assert.Equal(writableFile.SourceKey, modelsChange.SourceKey);
        Assert.Equal("rev-local", modelsChange.ExpectedSourceRevision);
    }

    [Fact]
    public void Gate2_DefinitionJson_WritableEmptyList_TargetsItsPairedExternalFile()
    {
        var definition = CreateAiProvidersDefinition();
        var writableFile = JsonFileSource("file:local", "appsettings.Local.json", isWritable: true);
        const string baselineJson = """{"Models":["gpt-4o"],"OpenAIProviders":[]}""";
        const string incomingJson = """{"Models":["gpt-4o"],"OpenAIProviders":[{"Url":"https://api.example.test","ApiKey":"sk-new-secret"}]}""";

        var snapshot = BuildRootSnapshot(
            definition,
            baselineJson,
            persistedVersion: null,
            values:
            [
                ScopeValue(definition, LogicalPath.FromProperties("Models"), """["gpt-4o"]""", source: null),
                ScopeValue(definition, LogicalPath.FromProperties("OpenAIProviders"), "[]", writableFile)
            ],
            fileRevisions: new Dictionary<string, string> { [writableFile.SourceKey] = "rev-local-7" });

        var service = CreateDraftService();
        var result = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = definition.Root,
            EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot,
            Json = incomingJson
        });

        Assert.Empty(result.ValidationIssues);
        var providerChange = Assert.Single(result.Changes);
        Assert.Equal(LogicalPath.FromProperties("OpenAIProviders"), providerChange.LogicalPath);
        Assert.Equal(ConfigurationMutationTargetKind.ExternalConfigurationSource, providerChange.TargetKind);
        Assert.Equal(writableFile.SourceKey, providerChange.SourceKey);
        Assert.Equal("rev-local-7", providerChange.ExpectedSourceRevision);
        Assert.True(providerChange.IsSensitive);
    }

    [Fact]
    public void Gate2_MixedSourcesUnderList_BlocksWholeListWriteAndPreventsCompactorCollapse()
    {
        var definition = CreateAiProvidersDefinition();
        var monicaStore = new ConfigurationSourceDescriptor
        {
            SourceKey = "monica",
            DisplayName = "Monica Effective Store",
            ProviderType = "MonicaStore",
            Kind = ConfigurationSourceKind.MonicaEffectiveStore,
            IsWritable = true
        };
        var envSource = new ConfigurationSourceDescriptor
        {
            SourceKey = "env",
            DisplayName = "EnvironmentVariables",
            ProviderType = "EnvironmentVariables",
            Kind = ConfigurationSourceKind.EnvironmentVariables,
            IsWritable = false
        };
        const string baselineJson = """{"Models":["gpt-4o"],"OpenAIProviders":[{"Url":"https://a","ApiKey":"sk-env"}]}""";
        const string incomingJson = """{"Models":["gpt-4o"],"OpenAIProviders":[{"Url":"https://b","ApiKey":"sk-env"}]}""";

        var listPath = LogicalPath.FromProperties("OpenAIProviders");
        var snapshot = BuildRootSnapshot(
            definition,
            baselineJson,
            persistedVersion: 3,
            values:
            [
                ScopeValue(definition, listPath.Append(new ListIndexSegment(0)).Append(new PropertySegment("Url")), "\"https://a\"", monicaStore),
                ScopeValue(definition, listPath.Append(new ListIndexSegment(0)).Append(new PropertySegment("ApiKey")), "\"sk-env\"", envSource)
            ]);

        var service = CreateDraftService();
        var result = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = definition.Root,
            EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot,
            Json = incomingJson
        });

        Assert.Empty(result.Changes);
        var issue = Assert.Single(result.ValidationIssues);
        Assert.Equal(listPath, issue.LogicalPath);
        Assert.Contains("EnvironmentVariables", issue.ValidationError, StringComparison.Ordinal);

        // Compactor must also refuse to collapse child changes into a mixed parent scope.
        var compactor = new ConfigurationPendingChangeCompactor(Localizer);
        var childChange = CreatePendingChange(definition, LogicalPath.FromProperties("Models"), """["gpt-5"]""", """["gpt-4o"]""");
        var compacted = compactor.Compact(definition, definition.Root, snapshot.Scope.Value, [childChange], editableScope: snapshot);
        Assert.Same(childChange, Assert.Single(compacted));
    }

    #endregion

    #region Gate 3 — Reorder Draft Preservation Against Zero-Diff JSON Analysis

    [Fact]
    public void Gate3_ReorderedKeyedList_ZeroDiffJsonAnalysisPreservesDraft_UntilRevertedToBaselineOrder()
    {
        var definition = CreateKeyedListDefinition();
        var listNode = definition.Root.Children.Single(child => child.Name == "Endpoints");
        var listPath = listNode.RelativePath;
        const string baselineJson = """[{"Id":"A","Url":"https://a"},{"Id":"B","Url":"https://b"}]""";
        const string reorderedJson = """[{"Id":"B","Url":"https://b"},{"Id":"A","Url":"https://a"}]""";

        var snapshot = BuildScopeSnapshot(definition, listNode, baselineJson, persistedVersion: 4);
        var store = new ConfigurationStateStore();
        var stagedReorder = CreatePendingChange(definition, listPath, reorderedJson, baselineJson)
            .WithTarget(definition, source: null, effectiveStoreVersion: 4, expectedSourceRevision: null);
        store.Stage(stagedReorder);

        var service = CreateDraftService();
        var editorDoc = service.BuildEditorDocument(definition, listNode, snapshot.Scope.Value, store.GetScope(definition.DefinitionKey, listPath));
        Assert.True(editorDoc.CanAnalyze);
        Assert.Equal(baselineJson, editorDoc.BaselineJson);

        // Re-analyzing the reordered JSON produces 0 item diffs, but MatchesBaseline MUST be false because array order differs.
        var reorderedResult = service.Analyze(
            new ConfigurationJsonDraftRequest
            {
                Definition = definition,
                ScopeNode = listNode,
                EffectiveValue = snapshot.Scope.Value,
                EditableScope = snapshot,
                Json = editorDoc.Json
            },
            editorDoc);

        Assert.True(reorderedResult.IsJsonValid);
        Assert.True(reorderedResult.AnalysisCompleted);
        Assert.Empty(reorderedResult.Changes);
        Assert.Empty(reorderedResult.ValidationIssues);
        Assert.False(reorderedResult.MatchesBaseline);

        Assert.False(store.TryReplaceJsonEditorScope(reorderedResult));
        Assert.Same(stagedReorder, store.Get(definition.DefinitionKey, listPath));

        // Reverting JSON to exact baseline order sets MatchesBaseline = true and clears the draft.
        var revertedResult = service.Analyze(
            new ConfigurationJsonDraftRequest
            {
                Definition = definition,
                ScopeNode = listNode,
                EffectiveValue = snapshot.Scope.Value,
                EditableScope = snapshot,
                Json = baselineJson
            },
            editorDoc);

        Assert.True(revertedResult.AnalysisCompleted);
        Assert.True(revertedResult.MatchesBaseline);
        Assert.True(store.TryReplaceJsonEditorScope(revertedResult));
        Assert.Empty(store.GetPending());
    }

    [Fact]
    public void Gate3_ReorderedListWithOtherEdit_CannotReplaceDraftWithOnlyItemPatch()
    {
        var definition = CreateKeyedListDefinition();
        var list = definition.Root.Children.Single();
        const string original = """[{"Id":"A","Url":"one"},{"Id":"B","Url":"two"}]""";
        const string reordered = """[{"Id":"B","Url":"two"},{"Id":"A","Url":"one"}]""";
        var snapshot = BuildScopeSnapshot(definition, list, original, 4);
        var store = new ConfigurationStateStore();
        var parent = CreatePendingChange(definition, list.RelativePath, reordered, original);
        store.Stage(parent);
        var service = CreateDraftService();
        var doc = service.BuildEditorDocument(definition, list, snapshot.Scope.Value, store.GetPending());
        var draft = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition, ScopeNode = list, EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot, Json = """[{"Id":"B","Url":"changed"},{"Id":"A","Url":"one"}]""", CompactChanges = false
        }, doc);

        Assert.True(draft.AnalysisCompleted);
        Assert.True(draft.HasUnrepresentedListOrder);
        Assert.Single(draft.Changes);
        Assert.False(store.TryReplaceJsonEditorScope(draft));
        Assert.Same(parent, Assert.Single(store.GetPending()));
    }

    [Fact]
    public void Gate3_FailedCandidateValidation_SetsAnalysisCompletedFalse_AndPreservesExistingDrafts()
    {
        var definition = CreateKeyedListDefinition();
        var listNode = definition.Root.Children.Single(child => child.Name == "Endpoints");
        var listPath = listNode.RelativePath;
        const string baselineJson = """[{"Id":"A","Url":"https://a"}]""";

        var snapshot = BuildScopeSnapshot(definition, listNode, baselineJson, persistedVersion: 2);
        var store = new ConfigurationStateStore();
        var existing = CreatePendingChange(definition, listPath, """[{"Id":"A","Url":"https://edited"}]""", baselineJson);
        store.Stage(existing);

        var failingValidator = Substitute.For<IConfigurationCandidateValidationService>();
        failingValidator.Validate(Arg.Any<ConfigurationDefinition>(), Arg.Any<LogicalPath>(), Arg.Any<string>())
            .Returns(_ => throw new InvalidOperationException("validator unavailable"));

        var service = CreateDraftService(failingValidator);
        var result = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = listNode,
            EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot,
            Json = baselineJson
        });

        Assert.False(result.AnalysisCompleted);
        Assert.False(result.MatchesBaseline);
        Assert.False(store.TryReplaceJsonEditorScope(result));
        Assert.Same(existing, store.Get(definition.DefinitionKey, listPath));
    }

    #endregion

    #region Gate 4 — Malformed Import Preservation & Share Pack Redaction / Merging

    [Fact]
    public void Gate4_MalformedRootImport_MergesRootValidationIssue_WithoutClearingExistingSensitiveDraft()
    {
        var definition = CreateAiProvidersDefinition();
        const string baselineJson = """{"Models":["gpt-4o"],"OpenAIProviders":[{"Url":"https://a","ApiKey":"sk-old"}]}""";
        var snapshot = BuildRootSnapshot(definition, baselineJson, persistedVersion: 5);

        var store = new ConfigurationStateStore();
        var existingSecretDraft = CreatePendingChange(
            definition,
            LogicalPath.FromProperties("OpenAIProviders"),
            """[{"Url":"https://a","ApiKey":"sk-rotated"}]""",
            """[{"Url":"https://a","ApiKey":"sk-old"}]""") with { IsSensitive = true };
        store.Stage(existingSecretDraft);

        var service = CreateDraftService();
        var malformedImport = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = definition.Root,
            EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot,
            Json = "[]",
            SkipSensitiveBySchema = true
        });

        Assert.Empty(malformedImport.Changes);
        var rootIssue = Assert.Single(malformedImport.ValidationIssues);
        Assert.Equal(LogicalPath.Root, rootIssue.LogicalPath);

        store.MergeImportDraft(malformedImport);

        // Existing staged secret rotation must remain intact alongside the new root validation issue.
        Assert.Same(existingSecretDraft, store.Get(definition.DefinitionKey, LogicalPath.FromProperties("OpenAIProviders")));
        Assert.Same(rootIssue, store.GetValidationIssue(definition.DefinitionKey, LogicalPath.Root));
    }

    [Fact]
    public void Gate4_ImportChildUnderExistingParentDraft_PreservesParentAndMergesOnlyIndependentChanges()
    {
        var definition = CreateSharePackDefinition();
        var parentPath = LogicalPath.FromProperties("Profiles");
        var parent = CreatePendingChange(definition, parentPath, """{"prod":{"Name":"one","Token":"staged"}}""");
        var child = CreatePendingChange(definition, parentPath.Append(new DictionaryKeySegment("prod")).Append(new PropertySegment("Name")), System.Text.Json.JsonSerializer.Serialize("new"));
        var other = CreatePendingChange(definition, LogicalPath.FromProperties("Endpoint"), System.Text.Json.JsonSerializer.Serialize("separate"));
        var store = new ConfigurationStateStore();
        store.Stage(parent);

        var merged = store.MergeImportDraft(new ConfigurationJsonDraftResult
        {
            DefinitionKey = definition.DefinitionKey, DefinitionDisplayName = definition.DisplayName,
            ScopePath = LogicalPath.Root, Changes = [child, other]
        });

        Assert.Equal(1, merged);
        Assert.Same(parent, store.Get(definition.DefinitionKey, parentPath));
        Assert.Same(other, store.Get(definition.DefinitionKey, other.LogicalPath));
        Assert.Null(store.Get(definition.DefinitionKey, child.LogicalPath));
    }

    [Fact]
    public void Gate4_SharePackExportAndImport_StripsUnknown_OmitsSensitiveKeyedList_AndMergesOnlyImportedPaths()
    {
        var definition = CreateSharePackDefinition();
        const string targetBaseline = """
        {
          "Endpoint": "https://old.example.test",
          "SecretScalar": "target-secret",
          "OpenAIProviders": [{"Url":"https://p1","ApiKey":"sk-target-1"}],
          "SecretKeyedList": [{"SecretKey":"k-secret-1","Label":"one"}],
          "Profiles": {
            "prod": {"Name":"Prod","Token":"tok-prod"},
            "extra-sensitive": {"Name":"Extra","Token":"tok-extra"}
          }
        }
        """;
        const string exportWithUnknown = """
        {
          "Endpoint": "https://old.example.test",
          "SecretScalar": "source-secret",
          "OpenAIProviders": [{"Url":"https://p1","ApiKey":"sk-source-1"}],
          "SecretKeyedList": [{"SecretKey":"k-secret-source","Label":"one"}],
          "Profiles": {"prod": {"Name":"Prod","Token":"tok-prod"}},
          "LegacyUnknown": "must-not-export"
        }
        """;

        var service = CreateDraftService();
        var exported = service.RedactForExport(JsonNode.Parse(exportWithUnknown), definition.Root, out var redactedPaths)!;
        var exportedJson = exported.ToJsonString();

        // Unknown property stripped unconditionally; sensitive-keyed list omitted at collection path without leaking key material.
        Assert.DoesNotContain("LegacyUnknown", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("k-secret-source", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("source-secret", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-source-1", exportedJson, StringComparison.Ordinal);
        Assert.DoesNotContain(redactedPaths, path => path.Contains("k-secret-source", StringComparison.Ordinal));
        Assert.Contains("SecretKeyedList", redactedPaths);
        Assert.Null(exported["SecretKeyedList"]);

        // Now import a share pack where OpenAIProviders has null ApiKey and Profiles omits target-only "extra-sensitive".
        const string incomingSharePack = """
        {
          "Endpoint": "https://imported.example.test",
          "SecretScalar": "ignored-secret",
          "OpenAIProviders": [{"Url":"https://imported-provider","ApiKey":null}],
          "SecretKeyedList": [{"SecretKey":"k-ignored","Label":"ignored"}],
          "Profiles": {
            "prod": {"Name":"Prod Updated","Token":"ignored-token"}
          }
        }
        """;
        var snapshot = BuildRootSnapshot(definition, targetBaseline, persistedVersion: 3);
        var importResult = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = definition.Root,
            EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot,
            Json = incomingSharePack,
            SkipSensitiveBySchema = true
        });

        // Ordinary fields imported cleanly.
        Assert.Contains(importResult.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("Endpoint")));
        Assert.Contains(importResult.Changes, change =>
            change.LogicalPath.Equals(LogicalPath.FromProperties("Profiles").Append(new DictionaryKeySegment("prod")).Append(new PropertySegment("Name"))));

        // Sensitive scalar, unkeyed list with sensitive descendant (even with null ApiKey), sensitive-keyed list, and target-only sensitive entry are ALL skipped with warnings.
        Assert.DoesNotContain(importResult.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("SecretScalar")));
        Assert.DoesNotContain(importResult.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("OpenAIProviders")));
        Assert.DoesNotContain(importResult.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("SecretKeyedList")));
        Assert.DoesNotContain(importResult.Changes, change =>
            change.LogicalPath.Equals(LogicalPath.FromProperties("Profiles").Append(new DictionaryKeySegment("extra-sensitive"))));
        Assert.True(importResult.RedactedSkipCount >= 4);
        Assert.Contains(importResult.Diagnostics, d =>
            d.Severity == ConfigurationImportDiagnosticSeverity.Warning
            && Equals(d.LogicalPath, LogicalPath.FromProperties("OpenAIProviders")));
        Assert.Contains(importResult.Diagnostics, d =>
            d.Severity == ConfigurationImportDiagnosticSeverity.Warning
            && Equals(d.LogicalPath, LogicalPath.FromProperties("Profiles").Append(new DictionaryKeySegment("extra-sensitive"))));

        // Merging into store preserves pre-existing drafts on skipped paths.
        var store = new ConfigurationStateStore();
        var existingSecretDraft = CreatePendingChange(definition, LogicalPath.FromProperties("SecretScalar"), "\"manual-draft\"", "\"target-secret\"");
        store.Stage(existingSecretDraft);
        store.MergeImportDraft(importResult);

        Assert.Same(existingSecretDraft, store.Get(definition.DefinitionKey, LogicalPath.FromProperties("SecretScalar")));
        Assert.NotNull(store.Get(definition.DefinitionKey, LogicalPath.FromProperties("Endpoint")));

        // Full migration pack (IncludeSensitive = true -> SkipSensitiveBySchema = false) imports sensitive fields & removals completely.
        var fullImport = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = definition.Root,
            EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot,
            Json = incomingSharePack,
            SkipSensitiveBySchema = false,
            CompactChanges = false
        });
        Assert.Contains(fullImport.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("SecretScalar")));
        Assert.Contains(fullImport.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("OpenAIProviders")));
        Assert.Contains(fullImport.Changes, change =>
            change.LogicalPath.Equals(LogicalPath.FromProperties("Profiles").Append(new DictionaryKeySegment("extra-sensitive")))
            && change.MutationKind == ConfigurationMutationKind.Remove);
    }

    [Fact]
    public void Gate4_SharePackRoundTrip_ExportedRedactedPaths_EmitWarningsAndPreserveDrafts()
    {
        var baseDefinition = CreateSharePackDefinition();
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
        var definition = baseDefinition with
        {
            Root = baseDefinition.Root with
            {
                Children = [.. baseDefinition.Root.Children, kafkaNode]
            }
        };

        const string sourceJson = """
        {
          "Endpoint": "https://exported.example.test",
          "SecretScalar": "source-secret",
          "OpenAIProviders": [{"Url":"https://p1","ApiKey":"sk-source-1"}],
          "SecretKeyedList": [{"SecretKey":"k-secret-source","Label":"one"}],
          "KafkaClusterConfigs": [{"Name":"prod-kafka","Brokers":"10.0.0.1:9092"}],
          "Profiles": {"prod": {"Name":"Prod Exported","Token":"tok-prod"}}
        }
        """;
        const string targetBaseline = """
        {
          "Endpoint": "https://target.example.test",
          "SecretScalar": "target-secret",
          "OpenAIProviders": [{"Url":"https://p-target","ApiKey":"sk-target-1"}],
          "SecretKeyedList": [{"SecretKey":"k-secret-target","Label":"target"}],
          "KafkaClusterConfigs": [{"Name":"target-kafka","Brokers":"10.0.0.2:9092"}],
          "Profiles": {"prod": {"Name":"Prod Target","Token":"tok-target"}}
        }
        """;

        var service = CreateDraftService();
        var exported = service.RedactForExport(JsonNode.Parse(sourceJson), definition.Root, out var redactedPaths)!;
        Assert.DoesNotContain("prod-kafka", exported.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("k-secret-source", exported.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("SecretKeyedList", redactedPaths);
        Assert.Contains("KafkaClusterConfigs", redactedPaths);

        // Round-trip the exported share pack WITH RedactedPaths AND SkipSensitiveBySchema = true.
        var snapshot = BuildRootSnapshot(definition, targetBaseline, persistedVersion: 6);
        var roundTripResult = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = definition.Root,
            EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot,
            Json = exported.ToJsonString(),
            RedactedPaths = new HashSet<string>(redactedPaths, StringComparer.OrdinalIgnoreCase),
            SkipSensitiveBySchema = true
        });

        Assert.True(roundTripResult.AnalysisCompleted);
        Assert.Contains(roundTripResult.Changes, c => c.LogicalPath.Equals(LogicalPath.FromProperties("Endpoint")));
        Assert.Contains(roundTripResult.Changes, c =>
            c.LogicalPath.Equals(LogicalPath.FromProperties("Profiles").Append(new DictionaryKeySegment("prod")).Append(new PropertySegment("Name"))));

        // Every sensitive collection/scalar redacted during export MUST still emit an explicit Warning on round-trip import.
        Assert.DoesNotContain(roundTripResult.Changes, c => c.LogicalPath.Equals(LogicalPath.FromProperties("SecretScalar")));
        Assert.DoesNotContain(roundTripResult.Changes, c => c.LogicalPath.Equals(LogicalPath.FromProperties("OpenAIProviders")));
        Assert.DoesNotContain(roundTripResult.Changes, c => c.LogicalPath.Equals(LogicalPath.FromProperties("SecretKeyedList")));
        Assert.DoesNotContain(roundTripResult.Changes, c => c.LogicalPath.Equals(LogicalPath.FromProperties("KafkaClusterConfigs")));

        Assert.Contains(roundTripResult.Diagnostics, d =>
            d.Severity == ConfigurationImportDiagnosticSeverity.Warning
            && Equals(d.LogicalPath, LogicalPath.FromProperties("SecretScalar")));
        Assert.Contains(roundTripResult.Diagnostics, d =>
            d.Severity == ConfigurationImportDiagnosticSeverity.Warning
            && Equals(d.LogicalPath, LogicalPath.FromProperties("OpenAIProviders")));
        Assert.Contains(roundTripResult.Diagnostics, d =>
            d.Severity == ConfigurationImportDiagnosticSeverity.Warning
            && Equals(d.LogicalPath, LogicalPath.FromProperties("SecretKeyedList")));
        Assert.Contains(roundTripResult.Diagnostics, d =>
            d.Severity == ConfigurationImportDiagnosticSeverity.Warning
            && Equals(d.LogicalPath, LogicalPath.FromProperties("KafkaClusterConfigs")));

        // Pre-existing drafts on skipped sensitive paths must survive MergeImportDraft untouched.
        var store = new ConfigurationStateStore();
        var existingKafkaDraft = CreatePendingChange(
            definition,
            LogicalPath.FromProperties("KafkaClusterConfigs"),
            """[{"Name":"staged-kafka","Brokers":"10.0.0.9:9092"}]""",
            """[{"Name":"target-kafka","Brokers":"10.0.0.2:9092"}]""") with { IsSensitive = true };
        store.Stage(existingKafkaDraft);
        store.MergeImportDraft(roundTripResult);

        Assert.Same(existingKafkaDraft, store.Get(definition.DefinitionKey, LogicalPath.FromProperties("KafkaClusterConfigs")));
        Assert.NotNull(store.Get(definition.DefinitionKey, LogicalPath.FromProperties("Endpoint")));
    }

    [Fact]
    public void SharePack_WhenPersistedShapeDiffersFromCurrentSchema_MasksUnclassifiedValuesAndRecordsPaths()
    {
        var definition = CreateSharePackDefinition();
        var exported = CreateDraftService().RedactForExport(
            JsonNode.Parse("""{"Endpoint":{"oldProperty":"opaque"},"SecretScalar":null,"SecretKeyedList":null}"""),
            definition.Root, out var paths)!;
        Assert.DoesNotContain("opaque", exported.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("Endpoint", paths);
        Assert.Contains("SecretScalar", paths);
        Assert.Contains("SecretKeyedList", paths);
        Assert.Null(exported["SecretKeyedList"]);
    }

    #endregion

    #region Gate 5 (S1) — Nullable Container First Assignment (null -> {} / null -> [])

    [Fact]
    public void Gate5_NullableContainers_NullToEmptyObjectDictionaryAndLists_StageContainerChanges()
    {
        var definition = CreateNullableContainersDefinition();
        const string nullBaseline = """{"NullableMap":null,"NullableKeyedList":null,"NullableUnkeyedList":null,"NullableObject":null}""";
        const string emptyIncoming = """{"NullableMap":{},"NullableKeyedList":[],"NullableUnkeyedList":[],"NullableObject":{}}""";

        var snapshot = BuildRootSnapshot(definition, nullBaseline, persistedVersion: 1);
        var service = CreateDraftService();

        // Editor baseline for a nullable container whose SnapshotValue is explicit JSON "null" MUST be editable (not unavailable).
        var mapNode = definition.Root.Children.Single(child => child.Name == "NullableMap");
        var mapEffective = new ConfigurationEffectiveValue
        {
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = mapNode.RelativePath,
            DisplayValue = null,
            SnapshotValue = ConfigurationStoredValue.Null,
            Version = 1
        };
        var mapDoc = service.BuildEditorDocument(definition, mapNode, mapEffective, []);
        Assert.True(mapDoc.CanAnalyze);
        Assert.False(mapDoc.PendingStateUnavailable);
        Assert.Equal("null", mapDoc.BaselineJson);

        // JSON analysis stages null -> {} and null -> [] for all four container kinds.
        var result = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = definition.Root,
            EffectiveValue = snapshot.Scope.Value,
            EditableScope = snapshot,
            Json = emptyIncoming,
            CompactChanges = false
        });

        Assert.True(result.AnalysisCompleted);
        Assert.Empty(result.ValidationIssues);
        Assert.Equal(4, result.Changes.Count);

        var mapChange = Assert.Single(result.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("NullableMap")));
        Assert.Equal("null", mapChange.OriginalValue!.Json);
        Assert.Equal("{}", mapChange.NewValue.Json);

        var keyedChange = Assert.Single(result.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("NullableKeyedList")));
        Assert.Equal("null", keyedChange.OriginalValue!.Json);
        Assert.Equal("[]", keyedChange.NewValue.Json);

        var unkeyedChange = Assert.Single(result.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("NullableUnkeyedList")));
        Assert.Equal("null", unkeyedChange.OriginalValue!.Json);
        Assert.Equal("[]", unkeyedChange.NewValue.Json);

        var objectChange = Assert.Single(result.Changes, change => change.LogicalPath.Equals(LogicalPath.FromProperties("NullableObject")));
        Assert.Equal("null", objectChange.OriginalValue!.Json);
        Assert.Equal("{}", objectChange.NewValue.Json);

        // ComplexDraftDiff also emits container Set patches for null -> {} and null -> [].
        var mapPatches = ConfigurationComplexDraftDiff.Compare(mapNode, original: null, draft: new JsonObject());
        var mapPatch = Assert.Single(mapPatches);
        Assert.Equal(mapNode.RelativePath, mapPatch.Path);
        Assert.Equal(ConfigurationMutationKind.Set, mapPatch.Kind);

        var keyedNode = definition.Root.Children.Single(child => child.Name == "NullableKeyedList");
        var keyedPatches = ConfigurationComplexDraftDiff.Compare(keyedNode, original: null, draft: new JsonArray());
        var keyedPatch = Assert.Single(keyedPatches);
        Assert.Equal(keyedNode.RelativePath, keyedPatch.Path);
        Assert.Equal(ConfigurationMutationKind.Set, keyedPatch.Kind);

        // Reverse transition non-null -> null also stages cleanly.
        var nonNullSnapshot = BuildRootSnapshot(definition, emptyIncoming, persistedVersion: 2);
        var toNullResult = service.Analyze(new ConfigurationJsonDraftRequest
        {
            Definition = definition,
            ScopeNode = definition.Root,
            EffectiveValue = nonNullSnapshot.Scope.Value,
            EditableScope = nonNullSnapshot,
            Json = nullBaseline,
            CompactChanges = false
        });
        Assert.Equal(4, toNullResult.Changes.Count);
        Assert.All(toNullResult.Changes, change => Assert.Equal("null", change.NewValue.Json));
    }

    [Theory]
    [InlineData("NullableKeyedList")]
    [InlineData("NullableUnkeyedList")]
    public void Gate5_VisualCompaction_PreservesExplicitNullSet(string name)
    {
        var definition = CreateNullableContainersDefinition();
        var node = definition.Root.Children.Single(child => child.Name == name);
        var snapshot = BuildScopeSnapshot(definition, node, "[]", 3);
        var draft = CreatePendingChange(definition, node.RelativePath, "null", "[]");
        var editor = CreateDraftService().BuildEditorDocument(definition, node, snapshot.Scope.Value, [draft]);
        Assert.Equal("null", editor.Json);
        var compacted = new ConfigurationPendingChangeCompactor(Localizer)
            .Compact(definition, node, snapshot.Scope.Value, [draft], editableScope: snapshot);
        var change = Assert.Single(compacted);
        Assert.Equal(ConfigurationMutationKind.Set, change.MutationKind);
        Assert.Equal("null", change.NewValue.Json);
        Assert.Equal("[]", change.OriginalValue!.Json);
        Assert.Null(ConfigurationPendingValueDocumentBuilder.Build(node, definition.DefinitionKey, "[]", compacted));
    }

    #endregion

    #region Helpers

    private static ConfigurationJsonDraftService CreateDraftService(
        IConfigurationCandidateValidationService? validator = null)
    {
        if (validator is null)
        {
            validator = Substitute.For<IConfigurationCandidateValidationService>();
            validator.Validate(Arg.Any<ConfigurationDefinition>(), Arg.Any<LogicalPath>(), Arg.Any<string>())
                .Returns(call =>
                {
                    var def = call.Arg<ConfigurationDefinition>();
                    var scope = call.Arg<LogicalPath>();
                    return new ConfigurationCandidateValidationReport
                    {
                        DefinitionKey = def.DefinitionKey,
                        DefinitionDisplayName = def.DisplayName,
                        ScopePath = scope,
                        Scope = ConfigurationValidationScope.CompleteAggregate,
                        Coverage = ConfigurationValidationCoverage.Complete
                    };
                });
        }

        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IConfigurationCandidateValidationService)).Returns(validator);
        var facade = new ConfigurationFacade(services);
        return new ConfigurationJsonDraftService(facade, Localizer, new ConfigurationPendingChangeCompactor(Localizer));
    }

    private static ConfigurationSourceDescriptor JsonFileSource(string key, string displayName, bool isWritable) => new()
    {
        SourceKey = key,
        DisplayName = displayName,
        ProviderType = "JsonConfigurationProvider",
        Kind = ConfigurationSourceKind.JsonFile,
        IsWritable = isWritable
    };

    private static ConfigurationEditableScopeSnapshot BuildRootSnapshot(
        ConfigurationDefinition definition,
        string rootJson,
        long? persistedVersion,
        IReadOnlyList<ConfigurationEditableScopeValue>? values = null,
        IReadOnlyDictionary<string, string>? fileRevisions = null)
    {
        return BuildScopeSnapshot(definition, definition.Root, rootJson, persistedVersion, values, fileRevisions);
    }

    private static ConfigurationEditableScopeSnapshot BuildScopeSnapshot(
        ConfigurationDefinition definition,
        ConfigurationNodeDefinition scopeNode,
        string scopeJson,
        long? persistedVersion,
        IReadOnlyList<ConfigurationEditableScopeValue>? values = null,
        IReadOnlyDictionary<string, string>? fileRevisions = null)
    {
        var scopeEntry = ScopeValue(definition, scopeNode.RelativePath, scopeJson, source: null, version: persistedVersion);
        var allValues = new List<ConfigurationEditableScopeValue> { scopeEntry };
        if (values is not null)
        {
            allValues.AddRange(values);
        }

        var fileSources = (fileRevisions ?? new Dictionary<string, string>())
            .ToDictionary(
                pair => pair.Key,
                pair => new ConfigurationJsonFilePhysicalValuesSnapshot { Revision = pair.Value },
                StringComparer.OrdinalIgnoreCase);

        return new ConfigurationEditableScopeSnapshot
        {
            Definition = definition,
            Values = allValues,
            PersistedDocument = persistedVersion is null
                ? null
                : new ConfigurationEffectiveValueDocument
                {
                    DefinitionKey = definition.DefinitionKey,
                    SchemaVersion = definition.SchemaVersion,
                    Version = persistedVersion.Value,
                    Json = scopeJson
                },
            FileSources = fileSources
        };
    }

    private static ConfigurationEditableScopeValue ScopeValue(
        ConfigurationDefinition definition,
        LogicalPath path,
        string json,
        ConfigurationSourceDescriptor? source,
        long? version = null)
    {
        var effective = new ConfigurationEffectiveValue
        {
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = path,
            DisplayValue = json,
            SnapshotValue = ConfigurationStoredValue.FromJson(json),
            IsSensitive = ConfigurationUiSensitivity.IsSensitivePath(definition.Root, path),
            Version = version,
            EffectiveSource = source
        };
        var chain = new ConfigurationSourceChain
        {
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = path,
            ConfigurationPath = path.ToCanonicalString(),
            Values = source is null
                ? []
                :
                [
                    new ConfigurationSourceValue
                    {
                        Source = source,
                        DisplayValue = json,
                        IsEffective = true,
                        IsSensitive = effective.IsSensitive
                    }
                ]
        };
        return new ConfigurationEditableScopeValue(effective, chain);
    }

    private static PendingChange CreatePendingChange(
        ConfigurationDefinition definition,
        LogicalPath path,
        string newJson,
        string? originalJson = null) => new()
    {
        DefinitionKey = definition.DefinitionKey,
        DefinitionDisplayName = definition.DisplayName,
        LogicalPath = path,
        NodeDisplayName = path.ToCanonicalString(),
        MutationKind = ConfigurationMutationKind.Set,
        NewValue = ConfigurationStoredValue.FromJson(newJson),
        OriginalValue = originalJson is null ? null : ConfigurationStoredValue.FromJson(originalJson),
        ExpectedSchemaVersion = definition.SchemaVersion,
        ExpectedSchemaHash = definition.SchemaHash
    };

    private static ConfigurationDefinition CreateAiProvidersDefinition(int schemaVersion = 1, string schemaHash = "ai-hash")
    {
        var modelsPath = LogicalPath.FromProperties("Models");
        var providersPath = LogicalPath.FromProperties("OpenAIProviders");
        var root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with
        {
            Children =
            [
                Node("Models", modelsPath, ConfigurationNodeKind.List) with
                {
                    ListTemplate = new() { ItemTemplate = Node("Item", LogicalPath.Root, ConfigurationNodeKind.Scalar) }
                },
                Node("OpenAIProviders", providersPath, ConfigurationNodeKind.List) with
                {
                    ListTemplate = new()
                    {
                        ItemTemplate = Node("Provider", LogicalPath.Root, ConfigurationNodeKind.Object) with
                        {
                            Children =
                            [
                                Node("Url", LogicalPath.FromProperties("Url"), ConfigurationNodeKind.Scalar),
                                Node("ApiKey", LogicalPath.FromProperties("ApiKey"), ConfigurationNodeKind.Scalar) with { IsSensitive = true }
                            ]
                        }
                    }
                }
            ]
        };

        return new ConfigurationDefinition
        {
            DefinitionKey = "Fips.OptionsAiProviders",
            SectionPath = "OptionsAiProviders",
            DisplayName = "AI Providers",
            ClrTypeName = "OptionsAiProviders",
            FromProject = "Test",
            SchemaVersion = schemaVersion,
            SchemaHash = schemaHash,
            Root = root
        };
    }

    private static ConfigurationDefinition CreateKeyedListDefinition()
    {
        var endpointsPath = LogicalPath.FromProperties("Endpoints");
        var root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with
        {
            Children =
            [
                Node("Endpoints", endpointsPath, ConfigurationNodeKind.List) with
                {
                    ListTemplate = new()
                    {
                        ItemKeyPropertyName = "Id",
                        ItemTemplate = Node("Endpoint", LogicalPath.Root, ConfigurationNodeKind.Object) with
                        {
                            Children =
                            [
                                Node("Id", LogicalPath.FromProperties("Id"), ConfigurationNodeKind.Scalar),
                                Node("Url", LogicalPath.FromProperties("Url"), ConfigurationNodeKind.Scalar)
                            ]
                        }
                    }
                }
            ]
        };

        return new ConfigurationDefinition
        {
            DefinitionKey = "Sample.KeyedEndpoints",
            SectionPath = "KeyedEndpoints",
            DisplayName = "Keyed Endpoints",
            ClrTypeName = "KeyedEndpointsOptions",
            FromProject = "Test",
            SchemaVersion = 1,
            SchemaHash = "keyed-hash",
            Root = root
        };
    }

    private static ConfigurationDefinition CreateSharePackDefinition()
    {
        var root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with
        {
            Children =
            [
                Node("Endpoint", LogicalPath.FromProperties("Endpoint"), ConfigurationNodeKind.Scalar),
                Node("SecretScalar", LogicalPath.FromProperties("SecretScalar"), ConfigurationNodeKind.Scalar) with { IsSensitive = true },
                Node("OpenAIProviders", LogicalPath.FromProperties("OpenAIProviders"), ConfigurationNodeKind.List) with
                {
                    ListTemplate = new()
                    {
                        ItemTemplate = Node("Provider", LogicalPath.Root, ConfigurationNodeKind.Object) with
                        {
                            Children =
                            [
                                Node("Url", LogicalPath.FromProperties("Url"), ConfigurationNodeKind.Scalar),
                                Node("ApiKey", LogicalPath.FromProperties("ApiKey"), ConfigurationNodeKind.Scalar) with { IsSensitive = true }
                            ]
                        }
                    }
                },
                Node("SecretKeyedList", LogicalPath.FromProperties("SecretKeyedList"), ConfigurationNodeKind.List) with
                {
                    ListTemplate = new()
                    {
                        ItemKeyPropertyName = "SecretKey",
                        ItemTemplate = Node("Item", LogicalPath.Root, ConfigurationNodeKind.Object) with
                        {
                            Children =
                            [
                                Node("SecretKey", LogicalPath.FromProperties("SecretKey"), ConfigurationNodeKind.Scalar) with { IsSensitive = true },
                                Node("Label", LogicalPath.FromProperties("Label"), ConfigurationNodeKind.Scalar)
                            ]
                        }
                    }
                },
                Node("Profiles", LogicalPath.FromProperties("Profiles"), ConfigurationNodeKind.Dictionary) with
                {
                    DictionaryTemplate = new()
                    {
                        KeyClrTypeName = "System.String",
                        ValueTemplate = Node("Profile", LogicalPath.Root, ConfigurationNodeKind.Object) with
                        {
                            Children =
                            [
                                Node("Name", LogicalPath.FromProperties("Name"), ConfigurationNodeKind.Scalar),
                                Node("Token", LogicalPath.FromProperties("Token"), ConfigurationNodeKind.Scalar) with { IsSensitive = true }
                            ]
                        }
                    }
                }
            ]
        };

        return new ConfigurationDefinition
        {
            DefinitionKey = "Sample.SharePack",
            SectionPath = "SharePack",
            DisplayName = "Share Pack",
            ClrTypeName = "SharePackOptions",
            FromProject = "Test",
            SchemaVersion = 1,
            SchemaHash = "share-hash",
            Root = root
        };
    }

    private static ConfigurationDefinition CreateNullableContainersDefinition()
    {
        var root = Node("Root", LogicalPath.Root, ConfigurationNodeKind.Object) with
        {
            Children =
            [
                Node("NullableMap", LogicalPath.FromProperties("NullableMap"), ConfigurationNodeKind.Dictionary) with
                {
                    IsNullable = true,
                    DictionaryTemplate = new()
                    {
                        KeyClrTypeName = "System.String",
                        ValueTemplate = Node("Val", LogicalPath.Root, ConfigurationNodeKind.Scalar)
                    }
                },
                Node("NullableKeyedList", LogicalPath.FromProperties("NullableKeyedList"), ConfigurationNodeKind.List) with
                {
                    IsNullable = true,
                    ListTemplate = new()
                    {
                        ItemKeyPropertyName = "Id",
                        ItemTemplate = Node("Item", LogicalPath.Root, ConfigurationNodeKind.Object) with
                        {
                            Children = [Node("Id", LogicalPath.FromProperties("Id"), ConfigurationNodeKind.Scalar)]
                        }
                    }
                },
                Node("NullableUnkeyedList", LogicalPath.FromProperties("NullableUnkeyedList"), ConfigurationNodeKind.List) with
                {
                    IsNullable = true,
                    ListTemplate = new()
                    {
                        ItemTemplate = Node("Item", LogicalPath.Root, ConfigurationNodeKind.Scalar)
                    }
                },
                Node("NullableObject", LogicalPath.FromProperties("NullableObject"), ConfigurationNodeKind.Object) with
                {
                    IsNullable = true,
                    Children = [Node("Name", LogicalPath.FromProperties("Name"), ConfigurationNodeKind.Scalar)]
                }
            ]
        };

        return new ConfigurationDefinition
        {
            DefinitionKey = "Sample.NullableContainers",
            SectionPath = "NullableContainers",
            DisplayName = "Nullable Containers",
            ClrTypeName = "NullableContainersOptions",
            FromProject = "Test",
            SchemaVersion = 1,
            SchemaHash = "nullable-hash",
            Root = root
        };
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

    #endregion
}
