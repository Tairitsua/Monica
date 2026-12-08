using System.Text.Json;
using System.Text.Json.Nodes;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;

namespace Monica.Configuration.UI.Support;

/// <summary>
/// Verifies whether staged drafts still match a newly loaded editable baseline snapshot.
/// </summary>
internal static class ConfigurationPendingBaselineVerifier
{
    /// <summary>
    /// Determines whether any scoped pending change has drifted from <paramref name="snapshot"/>.
    /// </summary>
    internal static bool HasDrift(
        IReadOnlyList<PendingChange> scopedChanges,
        ConfigurationEditableScopeSnapshot? snapshot)
    {
        if (scopedChanges.Count == 0)
        {
            return false;
        }

        if (snapshot is null)
        {
            return scopedChanges.Any(static change => change.IsBaselineDrifted);
        }

        return scopedChanges.Any(change => IsDrifted(change, snapshot));
    }

    /// <summary>
    /// Determines whether a single pending change has drifted from <paramref name="snapshot"/>.
    /// </summary>
    internal static bool IsDrifted(PendingChange change, ConfigurationEditableScopeSnapshot snapshot)
    {
        if (change.IsBaselineDrifted)
        {
            return true;
        }

        if (change.ExpectedSchemaVersion != snapshot.Definition.SchemaVersion)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(change.ExpectedSchemaHash)
            && !ConfigurationUiSensitivity.SameSchemaHash(change.ExpectedSchemaHash, snapshot.Definition.SchemaHash))
        {
            return true;
        }

        var latestValue = ReadLatestStoredValue(snapshot, change.LogicalPath);
        if (change.OriginalValue is not null)
        {
            if (!StoredJsonOrderedEquals(change.OriginalValue.Json, latestValue?.Json))
            {
                return true;
            }
        }
        else if (latestValue is not null && !string.Equals(latestValue.Json, "null", StringComparison.Ordinal))
        {
            return true;
        }

        var ownership = ConfigurationContainerSourceOwnership.Resolve(snapshot, change.LogicalPath);
        if (!MatchesTarget(change, ownership, snapshot))
        {
            return true;
        }

        if (change.TargetKind == ConfigurationMutationTargetKind.ExternalConfigurationSource)
        {
            if (string.IsNullOrWhiteSpace(change.SourceKey)
                || string.IsNullOrWhiteSpace(change.ExpectedSourceRevision))
            {
                return true;
            }

            if (!snapshot.FileSources.TryGetValue(change.SourceKey, out var fileSnapshot)
                || !string.Equals(fileSnapshot.Revision, change.ExpectedSourceRevision, StringComparison.Ordinal))
            {
                return true;
            }

            return false;
        }

        var currentVersion = ConfigurationContainerSourceOwnership.ResolveEffectiveStoreVersion(snapshot);
        if (change.ExpectedValueVersion is not null
            && currentVersion is not null
            && change.ExpectedValueVersion != currentVersion)
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads the latest concrete stored value at <paramref name="path"/> from <paramref name="snapshot"/>.
    /// </summary>
    internal static ConfigurationStoredValue? ReadLatestStoredValue(
        ConfigurationEditableScopeSnapshot snapshot,
        LogicalPath path)
    {
        var exact = snapshot.Values.FirstOrDefault(entry => entry.Value.LogicalPath.Equals(path));
        if (exact is not null)
        {
            return exact.Value.SnapshotValue;
        }

        var scopeJson = snapshot.Scope.Value.SnapshotValue?.Json ?? snapshot.Scope.Value.DisplayValue;
        if (scopeJson is null)
        {
            return null;
        }

        try
        {
            var rootNode = JsonNode.Parse(scopeJson);
            var scopeSchema = ConfigurationUiSensitivity.ResolveNode(snapshot.Definition.Root, snapshot.Scope.Value.LogicalPath);
            if (scopeSchema is null)
            {
                return null;
            }

            var value = ConfigurationComplexDraftDiff.Read(rootNode, scopeSchema, path);
            return value.Exists
                ? ConfigurationStoredValue.FromJson(value.Json?.ToJsonString() ?? "null")
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Determines whether a pending change's resolved ownership still matches the current snapshot ownership.
    /// </summary>
    internal static bool MatchesTarget(
        PendingChange change,
        ConfigurationWriteOwnership ownership,
        ConfigurationEditableScopeSnapshot snapshot)
    {
        if (!ownership.CanWrite)
        {
            return false;
        }

        var targetSource = ownership.WritableTargetSource;
        if (targetSource is not { Kind: not ConfigurationSourceKind.MonicaEffectiveStore })
        {
            return change.TargetKind == ConfigurationMutationTargetKind.MonicaEffectiveStore;
        }

        return change.TargetKind == ConfigurationMutationTargetKind.ExternalConfigurationSource
               && string.Equals(change.SourceKey, targetSource.SourceKey, StringComparison.OrdinalIgnoreCase)
               && snapshot.FileSources.ContainsKey(targetSource.SourceKey);
    }

    /// <summary>
    /// Compares two JSON strings for semantic equality with case-insensitive object property matching and strict array ordering.
    /// </summary>
    internal static bool StoredJsonOrderedEquals(string? leftJson, string? rightJson)
    {
        if (leftJson is null || rightJson is null)
        {
            return leftJson is null && rightJson is null;
        }

        try
        {
            return NormalizedJsonOrderedEquals(JsonNode.Parse(leftJson), JsonNode.Parse(rightJson));
        }
        catch (JsonException)
        {
            return string.Equals(leftJson, rightJson, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Compares two JSON nodes with unordered case-insensitive object properties and strict element ordering for arrays.
    /// </summary>
    internal static bool NormalizedJsonOrderedEquals(JsonNode? left, JsonNode? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (left is JsonArray leftArray && right is JsonArray rightArray)
        {
            if (leftArray.Count != rightArray.Count)
            {
                return false;
            }

            for (var index = 0; index < leftArray.Count; index++)
            {
                if (!NormalizedJsonOrderedEquals(leftArray[index], rightArray[index]))
                {
                    return false;
                }
            }

            return true;
        }

        if (left is JsonObject leftObject && right is JsonObject rightObject)
        {
            if (leftObject.Count != rightObject.Count)
            {
                return false;
            }

            var unmatched = rightObject.ToList();
            foreach (var leftPair in leftObject)
            {
                var matchIndex = unmatched.FindIndex(rightPair =>
                    string.Equals(leftPair.Key, rightPair.Key, StringComparison.OrdinalIgnoreCase));
                if (matchIndex < 0 || !NormalizedJsonOrderedEquals(leftPair.Value, unmatched[matchIndex].Value))
                {
                    return false;
                }

                unmatched.RemoveAt(matchIndex);
            }

            return true;
        }

        return left is JsonValue && right is JsonValue && JsonNode.DeepEquals(left, right);
    }
}
