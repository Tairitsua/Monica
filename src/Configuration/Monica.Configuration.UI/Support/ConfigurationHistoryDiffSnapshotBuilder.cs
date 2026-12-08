using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationHistoryDiffSnapshotBuilder
{
    private const string ROOT_KEY = "$root";

    public static string BuildOriginSnapshot(
        IReadOnlyList<ConfigurationValueHistory> rows,
        bool isRollbackPreview,
        IReadOnlyDictionary<string, ConfigurationStoredValue?> currentValuesByHistoryId,
        Func<ConfigurationValueHistory, bool> isSensitive,
        Func<string, string> definitionDisplay,
        Func<ConfigurationValueHistory, string> targetDisplay,
        string redactedLabel)
    {
        return BuildSnapshot(
            rows,
            group => isRollbackPreview
                ? CurrentValue(group.Latest, currentValuesByHistoryId)
                : group.Earliest.OldValue,
            isSensitive,
            definitionDisplay,
            targetDisplay,
            _ => redactedLabel);
    }

    private static ConfigurationStoredValue? CurrentValue(
        ConfigurationValueHistory latest,
        IReadOnlyDictionary<string, ConfigurationStoredValue?> currentValuesByHistoryId)
    {
        return currentValuesByHistoryId.TryGetValue(latest.HistoryId, out var currentValue)
            ? currentValue
            : null;
    }

    public static string BuildTargetSnapshot(
        IReadOnlyList<ConfigurationValueHistory> rows,
        bool isRollbackPreview,
        Func<ConfigurationValueHistory, bool> isSensitive,
        Func<string, string> definitionDisplay,
        Func<ConfigurationValueHistory, string> targetDisplay,
        string redactedLabel)
    {
        return BuildSnapshot(
            rows,
            group => isRollbackPreview ? group.Earliest.OldValue : group.Latest.NewValue,
            isSensitive,
            definitionDisplay,
            targetDisplay,
            _ => redactedLabel);
    }

    internal static (string Before, string After) BuildComparison(
        IReadOnlyList<ConfigurationValueHistory> rows,
        bool rollback,
        bool live,
        IReadOnlyDictionary<string, ConfigurationStoredValue?> current,
        Func<ConfigurationValueHistory, bool> sensitive,
        Func<string, string> definitionDisplay,
        Func<ConfigurationValueHistory, string> targetDisplay,
        string hidden,
        string hiddenBefore,
        string hiddenAfter,
        bool singleValue = false)
    {
        ConfigurationStoredValue? Before(HistoryPathGroup group) => rollback ? CurrentValue(group.Latest, current)
            : live ? group.Latest.NewValue : group.Earliest.OldValue;
        ConfigurationStoredValue? After(HistoryPathGroup group) => rollback ? group.Earliest.OldValue
            : live ? CurrentValue(group.Latest, current) : group.Latest.NewValue;
        bool HasHiddenChange(HistoryPathGroup group)
        {
            var left = Before(group);
            var right = After(group);
            if (live && right is null) return false;
            if (left is null || right is null) return left != right;
            return !ConfigurationPendingBaselineVerifier.StoredJsonOrderedEquals(left.Json, right.Json);
        }

        return (BuildSnapshot(rows, Before, sensitive, definitionDisplay, targetDisplay, g => HasHiddenChange(g) ? hiddenBefore : hidden, singleValue),
            BuildSnapshot(rows, After, sensitive, definitionDisplay, targetDisplay, g => HasHiddenChange(g) ? hiddenAfter : hidden, singleValue));
    }

    /// <summary>
    /// Builds a schema-aware history diff that separates current-schema sensitive masking from schema-removed field folding.
    /// </summary>
    internal static ConfigurationHistoryDiffResult BuildSchemaAwareComparison(
        IReadOnlyList<ConfigurationValueHistory> rows,
        bool rollback,
        bool live,
        IReadOnlyDictionary<string, ConfigurationStoredValue?> current,
        IReadOnlyDictionary<string, ConfigurationDefinition> definitions,
        Func<string, string> definitionDisplay,
        Func<ConfigurationValueHistory, string> targetDisplay,
        string sensitiveLabel,
        string driftedLabel,
        string hiddenBeforeLabel,
        string hiddenAfterLabel,
        bool revealSensitive = false,
        bool revealDrifted = false,
        bool singleValue = false)
    {
        var groups = CollapseByPath(rows, _ => false).ToArray();
        if (groups.Length == 0)
        {
            return new ConfigurationHistoryDiffResult("null", "null", false, false, false);
        }

        ConfigurationStoredValue? SelectBefore(HistoryPathGroup group) => rollback
            ? CurrentValue(group.Latest, current)
            : live ? group.Latest.NewValue : group.Earliest.OldValue;

        ConfigurationStoredValue? SelectAfter(HistoryPathGroup group) => rollback
            ? group.Earliest.OldValue
            : live ? CurrentValue(group.Latest, current) : group.Latest.NewValue;

        var hasSensitive = false;
        var hasDrifted = false;
        var hasHiddenChanges = false;

        if (groups.Length == 1 && (singleValue || groups[0].Earliest.LogicalPath.Depth == 0))
        {
            var pair = FormatGroupPair(
                groups[0],
                SelectBefore(groups[0]),
                SelectAfter(groups[0]),
                definitions,
                sensitiveLabel,
                driftedLabel,
                hiddenBeforeLabel,
                hiddenAfterLabel,
                revealSensitive,
                revealDrifted);
            return new ConfigurationHistoryDiffResult(
                pair.OriginText,
                pair.TargetText,
                pair.HasSensitiveFields,
                pair.HasDriftedFields,
                pair.HasHiddenChanges);
        }

        var includeDefinitionRoot = groups
            .Select(group => group.Earliest.DefinitionKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Skip(1)
            .Any();
        var includeTargetRoot = groups
            .Select(static group => group.TargetIdentity)
            .Distinct(HistoryTargetKeyComparer.Instance)
            .Skip(1)
            .Any();
        var beforeRoot = new JsonObject();
        var afterRoot = new JsonObject();
        var identities = new Dictionary<(string DefinitionKey, LogicalPath Path), int>();

        foreach (var group in groups)
        {
            var row = group.Earliest;
            var pair = FormatGroupPair(
                group,
                SelectBefore(group),
                SelectAfter(group),
                definitions,
                sensitiveLabel,
                driftedLabel,
                hiddenBeforeLabel,
                hiddenAfterLabel,
                revealSensitive,
                revealDrifted);
            hasSensitive |= pair.HasSensitiveFields;
            hasDrifted |= pair.HasDriftedFields;
            hasHiddenChanges |= pair.HasHiddenChanges;

            var maskedPath = ConfigurationUiSensitivity.MaskPath(row.LogicalPath,
                definitions.GetValueOrDefault(row.DefinitionKey)?.Root, prefix =>
                {
                    var key = (row.DefinitionKey, prefix);
                    if (!identities.TryGetValue(key, out var index))
                        identities[key] = index = identities.Count + 1;
                    return $"{ConfigurationUiSensitivity.MASK_TEXT}{index}";
                });
            hasSensitive |= !maskedPath.Equals(row.LogicalPath);
            var displayedPath = revealSensitive ? row.LogicalPath : maskedPath;
            AttachFormattedNode(beforeRoot, row, ParseFormattedNode(pair.OriginText), includeTargetRoot, includeDefinitionRoot, definitionDisplay, targetDisplay, displayedPath);
            AttachFormattedNode(afterRoot, row, ParseFormattedNode(pair.TargetText), includeTargetRoot, includeDefinitionRoot, definitionDisplay, targetDisplay, displayedPath);
        }

        return new ConfigurationHistoryDiffResult(
            beforeRoot.ToJsonString(ConfigurationJsonDisplayFormatter.ReadableJsonOptions),
            afterRoot.ToJsonString(ConfigurationJsonDisplayFormatter.ReadableJsonOptions),
            hasSensitive,
            hasDrifted,
            hasHiddenChanges);
    }

    private static ConfigurationUnifiedVersionJsonDisplayPair FormatGroupPair(
        HistoryPathGroup group,
        ConfigurationStoredValue? before,
        ConfigurationStoredValue? after,
        IReadOnlyDictionary<string, ConfigurationDefinition> definitions,
        string sensitiveLabel,
        string driftedLabel,
        string hiddenBeforeLabel,
        string hiddenAfterLabel,
        bool revealSensitive,
        bool revealDrifted)
    {
        definitions.TryGetValue(group.Latest.DefinitionKey, out var definition);
        var classification = ConfigurationUiSensitivity.ClassifyHistoryRow(group.Latest, definition);
        if (classification.IsSchemaRemovedField)
        {
            return ConfigurationUnifiedVersionJsonFormatter.FormatNodeComparison(
                before?.Json,
                after?.Json,
                schema: null,
                sensitiveLabel,
                driftedLabel,
                hiddenBeforeLabel,
                hiddenAfterLabel,
                revealSensitive,
                revealDrifted);
        }

        var nodeSchema = classification.ResolvedNode;
        var isAncestorSensitive = definition is not null
                                  && nodeSchema is not null
                                  && !nodeSchema.IsSensitive
                                  && ConfigurationUiSensitivity.IsSensitivePath(definition.Root, group.Latest.LogicalPath);

        return ConfigurationUnifiedVersionJsonFormatter.FormatNodeComparison(
            before?.Json,
            after?.Json,
            nodeSchema,
            sensitiveLabel,
            driftedLabel,
            hiddenBeforeLabel,
            hiddenAfterLabel,
            revealSensitive,
            revealDrifted,
            isAncestorSensitive);
    }

    private static void AttachFormattedNode(
        JsonObject root,
        ConfigurationValueHistory row,
        JsonNode? node,
        bool includeTargetRoot,
        bool includeDefinitionRoot,
        Func<string, string> definitionDisplay,
        Func<ConfigurationValueHistory, string> targetDisplay,
        LogicalPath? presentationPath = null)
    {
        var destinationRoot = root;
        var path = presentationPath ?? row.LogicalPath;
        if (includeTargetRoot)
        {
            var targetKey = targetDisplay(row);
            if (root[targetKey] is not JsonObject targetRoot)
            {
                targetRoot = new JsonObject();
                root[targetKey] = targetRoot;
            }

            destinationRoot = targetRoot;
        }

        if (includeDefinitionRoot)
        {
            var definitionKey = BuildDefinitionNodeKey(row.DefinitionKey, definitionDisplay);
            if (destinationRoot[definitionKey] is not JsonObject definitionRoot)
            {
                definitionRoot = new JsonObject();
                destinationRoot[definitionKey] = definitionRoot;
            }

            SetPath(definitionRoot, path, node);
            return;
        }

        SetPath(destinationRoot, path, node);
    }

    private static JsonNode? ParseFormattedNode(string formattedJson)
    {
        if (string.IsNullOrWhiteSpace(formattedJson))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(formattedJson);
        }
        catch (JsonException)
        {
            return JsonValue.Create(formattedJson);
        }
    }

    private static string BuildSnapshot(
        IReadOnlyList<ConfigurationValueHistory> rows,
        Func<HistoryPathGroup, ConfigurationStoredValue?> selectValue,
        Func<ConfigurationValueHistory, bool> isSensitive,
        Func<string, string> definitionDisplay,
        Func<ConfigurationValueHistory, string> targetDisplay,
        Func<HistoryPathGroup, string> redactedLabel,
        bool singleValue = false)
    {
        var groups = CollapseByPath(rows, isSensitive).ToArray();
        if (groups.Length == 0)
        {
            return "null";
        }

        if (groups.Length == 1 && (singleValue || groups[0].Earliest.LogicalPath.Depth == 0))
        {
            return FormatJson(CreateNode(selectValue(groups[0]), groups[0].IsSensitive, redactedLabel(groups[0])));
        }

        var includeDefinitionRoot = groups
            .Select(group => group.Earliest.DefinitionKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Skip(1)
            .Any();
        var includeTargetRoot = groups
            .Select(static group => group.TargetIdentity)
            .Distinct(HistoryTargetKeyComparer.Instance)
            .Skip(1)
            .Any();
        var root = new JsonObject();

        foreach (var group in groups)
        {
            var row = group.Earliest;
            var node = CreateNode(selectValue(group), group.IsSensitive, redactedLabel(group));
            AttachFormattedNode(root, row, node, includeTargetRoot, includeDefinitionRoot, definitionDisplay, targetDisplay);
        }

        return root.ToJsonString(ConfigurationJsonDisplayFormatter.ReadableJsonOptions);
    }

    private static IReadOnlyList<HistoryPathGroup> CollapseByPath(
        IReadOnlyList<ConfigurationValueHistory> rows,
        Func<ConfigurationValueHistory, bool> isSensitive)
    {
        return rows
            .GroupBy(
                row => new HistoryPathKey(
                    BuildTargetKey(row),
                    row.DefinitionKey,
                    row.LogicalPath.ToCanonicalString()),
                HistoryPathKeyComparer.Instance)
            .Select(group =>
            {
                var ordered = group
                    .OrderBy(row => row.ModifiedTime)
                    .ThenBy(row => row.Version)
                    .ThenBy(row => row.HistoryId, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return new HistoryPathGroup(group.Key.Target, ordered[0], ordered[^1], ordered.Any(isSensitive));
            })
            .OrderBy(static group => group.TargetIdentity.TargetKind)
            .ThenBy(static group => group.TargetIdentity.PhysicalPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static group => group.TargetIdentity.ProviderType, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static group => group.TargetIdentity.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Earliest.DefinitionKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Earliest.LogicalPath.ToCanonicalString(), StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static HistoryTargetKey BuildTargetKey(ConfigurationValueHistory row)
    {
        if (row.TargetKind == ConfigurationMutationTargetKind.MonicaEffectiveStore)
        {
            return new HistoryTargetKey(row.TargetKind, null, null, null);
        }

        return string.IsNullOrWhiteSpace(row.SourcePhysicalPath)
            ? new HistoryTargetKey(
                row.TargetKind,
                PhysicalPath: null,
                row.SourceProviderType,
                row.SourceDisplayName)
            : new HistoryTargetKey(
                row.TargetKind,
                row.SourcePhysicalPath,
                ProviderType: null,
                DisplayName: null);
    }

    private static void SetPath(JsonObject root, LogicalPath path, JsonNode? value)
    {
        if (path.Depth == 0)
        {
            root[ROOT_KEY] = value;
            return;
        }

        var current = root;
        for (var i = 0; i < path.Segments.Count - 1; i++)
        {
            var key = SegmentKey(path.Segments[i]);
            if (current[key] is not JsonObject next)
            {
                next = new JsonObject();
                current[key] = next;
            }

            current = next;
        }

        current[SegmentKey(path.Segments[^1])] = value;
    }

    private static JsonNode? CreateNode(ConfigurationStoredValue? value, bool isSensitive, string redactedLabel)
    {
        if (isSensitive && ConfigurationUiSensitivity.HasNonEmptyStoredValue(value))
        {
            return JsonValue.Create(redactedLabel);
        }

        if (value is null)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(value.Json);
        }
        catch (JsonException)
        {
            return JsonValue.Create(value.Json);
        }
    }

    private static string FormatJson(JsonNode? node)
    {
        return node?.ToJsonString(ConfigurationJsonDisplayFormatter.ReadableJsonOptions) ?? "null";
    }

    private static string BuildDefinitionNodeKey(string definitionKey, Func<string, string> definitionDisplay)
    {
        var display = definitionDisplay(definitionKey);
        return string.Equals(display, definitionKey, StringComparison.OrdinalIgnoreCase)
            ? definitionKey
            : $"{display} [{definitionKey}]";
    }

    private static string SegmentKey(ConfigurationPathSegment segment)
    {
        return segment switch
        {
            PropertySegment property => property.Name,
            DictionaryKeySegment dictionaryKey => dictionaryKey.Key,
            ListItemKeySegment itemKey => itemKey.ItemKey,
            ListIndexSegment index => index.Index.ToString(CultureInfo.InvariantCulture),
            _ => segment.Value
        };
    }

    private sealed record HistoryTargetKey(
        ConfigurationMutationTargetKind TargetKind,
        string? PhysicalPath,
        string? ProviderType,
        string? DisplayName);

    private sealed record HistoryPathKey(
        HistoryTargetKey Target,
        string DefinitionKey,
        string LogicalPath);

    private sealed record HistoryPathGroup(
        HistoryTargetKey TargetIdentity,
        ConfigurationValueHistory Earliest,
        ConfigurationValueHistory Latest,
        bool IsSensitive);

    private sealed class HistoryTargetKeyComparer : IEqualityComparer<HistoryTargetKey>
    {
        public static HistoryTargetKeyComparer Instance { get; } = new();

        public bool Equals(HistoryTargetKey? left, HistoryTargetKey? right)
        {
            return ReferenceEquals(left, right)
                   || left is not null
                   && right is not null
                   && left.TargetKind == right.TargetKind
                   && StringComparer.OrdinalIgnoreCase.Equals(left.PhysicalPath, right.PhysicalPath)
                   && StringComparer.OrdinalIgnoreCase.Equals(left.ProviderType, right.ProviderType)
                   && StringComparer.OrdinalIgnoreCase.Equals(left.DisplayName, right.DisplayName);
        }

        public int GetHashCode(HistoryTargetKey key)
        {
            var hash = new HashCode();
            hash.Add(key.TargetKind);
            hash.Add(key.PhysicalPath, StringComparer.OrdinalIgnoreCase);
            hash.Add(key.ProviderType, StringComparer.OrdinalIgnoreCase);
            hash.Add(key.DisplayName, StringComparer.OrdinalIgnoreCase);
            return hash.ToHashCode();
        }
    }

    private sealed class HistoryPathKeyComparer : IEqualityComparer<HistoryPathKey>
    {
        public static HistoryPathKeyComparer Instance { get; } = new();

        public bool Equals(HistoryPathKey? left, HistoryPathKey? right)
        {
            return ReferenceEquals(left, right)
                   || left is not null
                   && right is not null
                   && HistoryTargetKeyComparer.Instance.Equals(left.Target, right.Target)
                   && StringComparer.OrdinalIgnoreCase.Equals(left.DefinitionKey, right.DefinitionKey)
                   && StringComparer.OrdinalIgnoreCase.Equals(left.LogicalPath, right.LogicalPath);
        }

        public int GetHashCode(HistoryPathKey key)
        {
            var hash = new HashCode();
            hash.Add(HistoryTargetKeyComparer.Instance.GetHashCode(key.Target));
            hash.Add(key.DefinitionKey, StringComparer.OrdinalIgnoreCase);
            hash.Add(key.LogicalPath, StringComparer.OrdinalIgnoreCase);
            return hash.ToHashCode();
        }
    }
}

internal sealed record ConfigurationHistoryDiffResult(
    string Before,
    string After,
    bool HasSensitiveContent,
    bool HasDriftedContent,
    bool HasHiddenChanges);
