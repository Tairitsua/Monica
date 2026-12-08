using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Support;

namespace Monica.Configuration.UI.State;

internal static class PendingChangeBaselineExtensions
{
    /// <summary>
    /// Reconciles one staged draft against a fresh paired editable scope snapshot without advancing drifted baselines.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> when the current effective state already converged to the draft's target value;
    /// an updated non-drifted draft when schema, original value, and ownership still match;
    /// or the draft marked <see cref="PendingChange.IsBaselineDrifted"/> without advancing its concurrency tokens.
    /// </returns>
    public static PendingChange? ReconcileWithSnapshot(
        this PendingChange change,
        ConfigurationEditableScopeSnapshot snapshot,
        IStringLocalizer<ConfigurationUIResource> localizer)
    {
        var definition = snapshot.Definition;
        var schema = ConfigurationUiSensitivity.ResolveNode(definition.Root, change.LogicalPath);
        if (schema is null)
        {
            return change with { IsBaselineDrifted = true };
        }

        var latestValue = ConfigurationPendingBaselineVerifier.ReadLatestStoredValue(snapshot, change.LogicalPath);
        if (HasConverged(change, latestValue))
        {
            return null;
        }

        var schemaMatches = change.ExpectedSchemaVersion == definition.SchemaVersion
                            && (string.IsNullOrWhiteSpace(change.ExpectedSchemaHash)
                                || ConfigurationUiSensitivity.SameSchemaHash(change.ExpectedSchemaHash, definition.SchemaHash));
        var originalMatches = change.OriginalValue is not null
            ? ConfigurationPendingBaselineVerifier.StoredJsonOrderedEquals(change.OriginalValue.Json, latestValue?.Json)
            : latestValue is null || string.Equals(latestValue.Json, "null", StringComparison.Ordinal);

        var ownership = ConfigurationContainerSourceOwnership.Resolve(snapshot, change.LogicalPath);
        var ownershipMatches = ConfigurationPendingBaselineVerifier.MatchesTarget(change, ownership, snapshot);

        if (!schemaMatches || !originalMatches || !ownershipMatches)
        {
            return change with { IsBaselineDrifted = true };
        }

        var targetSource = ownership.WritableTargetSource;
        var effectiveStoreVersion = ConfigurationContainerSourceOwnership.ResolveEffectiveStoreVersion(snapshot);
        var sourceRevision = ConfigurationContainerSourceOwnership.ResolveExpectedSourceRevision(snapshot, targetSource);
        var isSensitive = change.IsSensitive || ConfigurationUiSensitivity.IsPathOrSubtreeSensitive(definition.Root, change.LogicalPath);
        var effectiveValue = snapshot.Values.FirstOrDefault(entry => entry.Value.LogicalPath.Equals(change.LogicalPath))?.Value;

        var refreshed = change with
        {
            DefinitionDisplayName = definition.DisplayName,
            NodeDisplayName = DisplayName(schema),
            OriginalValue = latestValue ?? change.OriginalValue,
            OriginalDisplayValue = CreateOriginalDisplayValue(schema, latestValue, effectiveValue, localizer),
            IsSensitive = isSensitive,
            NodeKind = schema.NodeKind,
            ValueKind = schema.ValueKind,
            ReloadBehavior = schema.ResolveEffectiveReloadBehavior(definition)
        };

        return refreshed.WithTarget(definition, targetSource, effectiveStoreVersion, sourceRevision);
    }

    public static bool HasSameOriginalAndNewValue(this PendingChange change)
    {
        if (change.OriginalValue is null)
        {
            return false;
        }

        return ConfigurationPendingBaselineVerifier.StoredJsonOrderedEquals(change.OriginalValue.Json, change.NewValue.Json);
    }

    private static bool HasConverged(PendingChange change, ConfigurationStoredValue? latestValue)
    {
        if (change.MutationKind == ConfigurationMutationKind.Remove)
        {
            return latestValue is null;
        }

        return latestValue is not null
               && ConfigurationPendingBaselineVerifier.StoredJsonOrderedEquals(latestValue.Json, change.NewValue.Json);
    }

    private static string? CreateOriginalDisplayValue(
        ConfigurationNodeDefinition schema,
        ConfigurationStoredValue? storedValue,
        ConfigurationEffectiveValue? effectiveValue,
        IStringLocalizer<ConfigurationUIResource> localizer)
    {
        if (storedValue is null)
        {
            return null;
        }

        if (schema.NodeKind == ConfigurationNodeKind.Scalar)
        {
            var raw = effectiveValue?.DisplayValue ?? TryScalarDisplay(storedValue.Json);
            return raw is null ? null : ConfigurationScalarValueCodec.NormalizeDisplayValue(schema, raw);
        }

        return ConfigurationJsonDisplayFormatter.Format(storedValue.Json, schema, localizer["State:Value:Sensitive"]);
    }

    private static string? TryScalarDisplay(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => document.RootElement.GetString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => document.RootElement.GetRawText()
            };
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static string DisplayName(ConfigurationNodeDefinition schema)
    {
        return string.IsNullOrWhiteSpace(schema.DisplayName)
            ? schema.Name
            : schema.DisplayName!;
    }
}
