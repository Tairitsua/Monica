using System.Text.Json;
using System.Text.Json.Nodes;
using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

/// <summary>
/// Centralizes schema-driven sensitivity resolution and historical schema-drift classification for Configuration UI.
/// </summary>
internal static class ConfigurationUiSensitivity
{
    internal const string MASK_TEXT = "••••••••";

    /// <summary>
    /// Resolves a logical path against a schema tree using case-insensitive property matching.
    /// </summary>
    internal static ConfigurationNodeDefinition? ResolveNode(ConfigurationNodeDefinition root, LogicalPath path)
    {
        var current = root;
        foreach (var segment in path.Segments)
        {
            current = ResolveChild(current, segment);
            if (current is null)
            {
                return null;
            }
        }

        return current;
    }

    /// <summary>
    /// Resolves one child schema node for a path segment using case-insensitive property matching.
    /// </summary>
    internal static ConfigurationNodeDefinition? ResolveChild(ConfigurationNodeDefinition parent, ConfigurationPathSegment segment)
    {
        return segment switch
        {
            PropertySegment property => parent.Children.FirstOrDefault(child =>
                string.Equals(child.Name, property.Name, StringComparison.OrdinalIgnoreCase)),
            DictionaryKeySegment => parent.DictionaryTemplate?.ValueTemplate,
            ListItemKeySegment or ListIndexSegment => parent.ListTemplate?.ItemTemplate,
            _ => null
        };
    }

    /// <summary>
    /// Determines whether the target path or any ancestor along the path is marked sensitive.
    /// </summary>
    internal static bool IsSensitivePath(ConfigurationNodeDefinition root, LogicalPath path)
    {
        var current = root;
        if (current.IsSensitive)
        {
            return true;
        }

        foreach (var segment in path.Segments)
        {
            current = ResolveChild(current, segment);
            if (current is null)
            {
                return false;
            }

            if (current.IsSensitive)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether a schema node or any descendant in its object, dictionary, or list template is sensitive.
    /// </summary>
    internal static bool HasSensitiveSubtree(ConfigurationNodeDefinition node)
    {
        return node.IsSensitive
               || node.Children.Any(HasSensitiveSubtree)
               || node.DictionaryTemplate?.ValueTemplate is { } dictionaryValue && HasSensitiveSubtree(dictionaryValue)
               || node.ListTemplate?.ItemTemplate is { } listItem && HasSensitiveSubtree(listItem);
    }

    /// <summary>
    /// Determines whether the path inherits sensitivity from an ancestor or contains any sensitive descendant.
    /// </summary>
    internal static bool IsPathOrSubtreeSensitive(ConfigurationNodeDefinition root, LogicalPath path)
    {
        var current = root;
        if (current.IsSensitive)
        {
            return true;
        }

        foreach (var segment in path.Segments)
        {
            current = ResolveChild(current, segment);
            if (current is null)
            {
                return false;
            }

            if (current.IsSensitive)
            {
                return true;
            }
        }

        return HasSensitiveSubtree(current);
    }

    /// <summary>
    /// Determines whether a keyed list's stable identity property is sensitive directly or by inheritance.
    /// </summary>
    internal static bool IsListItemKeySensitive(ConfigurationNodeDefinition listNode)
    {
        if (listNode.ListTemplate is not { SupportsPerItemMutation: true, ItemKeyPropertyName: { Length: > 0 } keyProperty })
        {
            return false;
        }

        if (listNode.IsSensitive || listNode.ListTemplate.ItemTemplate.IsSensitive)
        {
            return true;
        }

        var keySchema = listNode.ListTemplate.ItemTemplate.Children.FirstOrDefault(child =>
            string.Equals(child.Name, keyProperty, StringComparison.OrdinalIgnoreCase));
        return keySchema?.IsSensitive is true;
    }

    /// <summary>
    /// Replaces sensitive stable identities in a display-only path. Unknown schemas cannot prove a key is public.
    /// The actual path must remain unchanged for mutations, validation correlation and navigation.
    /// </summary>
    internal static LogicalPath MaskPath(LogicalPath path, ConfigurationNodeDefinition? root = null,
        Func<LogicalPath, string>? identityLabel = null)
    {
        var current = root;
        var inheritedSensitive = current?.IsSensitive == true;
        var segments = path.Segments.ToArray();
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            string MaskIdentity() => identityLabel?.Invoke(new LogicalPath(path.Segments.Take(index + 1).ToArray())) ?? MASK_TEXT;
            if (segment is ListItemKeySegment && (current?.ListTemplate is null || inheritedSensitive || IsListItemKeySensitive(current)))
                segments[index] = new ListItemKeySegment(MaskIdentity());
            else if (segment is DictionaryKeySegment && (current?.DictionaryTemplate is null || inheritedSensitive))
                segments[index] = new DictionaryKeySegment(MaskIdentity());
            current = current is null ? null : ResolveChild(current, segment);
            inheritedSensitive |= current?.IsSensitive == true;
        }

        return new LogicalPath(segments);
    }

    internal static string DisplayPath(LogicalPath path, ConfigurationNodeDefinition? root = null) =>
        MaskPath(path, root).ToCanonicalString();

    internal static string DisplayPath(string path, ConfigurationNodeDefinition? root = null)
    {
        try { return DisplayPath(LogicalPath.Parse(path), root); }
        catch (Exception exception) when (exception is ArgumentException or FormatException) { return MASK_TEXT; }
    }

    internal static string? DisplayProjectedPath(string? projectedPath, LogicalPath original, LogicalPath masked)
    {
        if (projectedPath is null || original.Equals(masked)) return projectedPath;
        var parts = projectedPath.Split(':');
        var offset = parts.Length - original.Depth;
        if (offset < 0) return MASK_TEXT;
        for (var index = 0; index < original.Depth; index++)
            if (!original.Segments[index].Equals(masked.Segments[index]))
                parts[offset + index] = MASK_TEXT;
        return string.Join(':', parts);
    }

    internal static string? DisplayProjectedPath(string? projectedPath, LogicalPath original,
        ConfigurationNodeDefinition? root = null) => DisplayProjectedPath(projectedPath, original, MaskPath(original, root));

    /// <summary>
    /// Determines whether a text value is non-empty (empty strings and nulls are never masked).
    /// </summary>
    internal static bool HasNonEmptyText(string? value)
    {
        return !string.IsNullOrEmpty(value);
    }

    /// <summary>
    /// Determines whether a JSON node carries a non-empty value (null, empty string, empty object, and empty array are not masked).
    /// </summary>
    internal static bool HasNonEmptyJson(JsonNode? node)
    {
        return node switch
        {
            null => false,
            JsonValue jsonValue when jsonValue.TryGetValue<string>(out var text) => text.Length > 0,
            JsonObject jsonObject => jsonObject.Count > 0,
            JsonArray jsonArray => jsonArray.Count > 0,
            _ => true
        };
    }

    /// <summary>
    /// Determines whether a stored JSON value represents non-empty content.
    /// </summary>
    internal static bool HasNonEmptyStoredValue(ConfigurationStoredValue? storedValue)
    {
        if (storedValue is null || string.IsNullOrEmpty(storedValue.Json))
        {
            return false;
        }

        try
        {
            return HasNonEmptyJson(JsonNode.Parse(storedValue.Json));
        }
        catch (JsonException)
        {
            return !string.IsNullOrEmpty(storedValue.Json);
        }
    }

    /// <summary>
    /// Unwraps a stored JSON value for plain display without mistaking JSON <c>null</c> or empty strings for non-empty text.
    /// </summary>
    internal static string? UnwrapStoredValueForDisplay(ConfigurationStoredValue? storedValue)
    {
        if (storedValue is null || string.IsNullOrEmpty(storedValue.Json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(storedValue.Json);
            return document.RootElement.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => document.RootElement.GetString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => storedValue.Json
            };
        }
        catch (JsonException)
        {
            return storedValue.Json;
        }
    }

    /// <summary>
    /// Determines whether a raw text or JSON string carries non-empty content (null, empty string, <c>{}</c>, and <c>[]</c> are empty).
    /// </summary>
    internal static bool HasNonEmptyDisplayValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var trimmed = value.AsSpan().Trim();
        if (trimmed.IsEmpty)
        {
            return false;
        }

        if (trimmed[0] is '{' or '[' or '"' || trimmed.Equals("null", StringComparison.Ordinal))
        {
            try
            {
                return HasNonEmptyJson(JsonNode.Parse(value));
            }
            catch (JsonException)
            {
                return true;
            }
        }

        return true;
    }

    /// <summary>
    /// Classifies a history row by separating current-schema sensitivity from schema drift and removed fields.
    /// </summary>
    internal static HistoryRowSensitivity ClassifyHistoryRow(
        ConfigurationValueHistory row,
        IReadOnlyDictionary<string, ConfigurationDefinition> definitions)
    {
        definitions.TryGetValue(row.DefinitionKey, out var definition);
        return ClassifyHistoryRow(row, definition);
    }

    /// <summary>
    /// Classifies a history row against a resolved current definition.
    /// </summary>
    internal static HistoryRowSensitivity ClassifyHistoryRow(
        ConfigurationValueHistory row,
        ConfigurationDefinition? definition)
    {
        if (definition is null)
        {
            return new HistoryRowSensitivity(
                IsSensitive: false,
                IsSchemaRemovedField: true,
                HasSchemaDrift: true,
                ResolvedNode: null);
        }

        var pathClassification = ClassifyPath(definition, row.LogicalPath);
        var schemaVersionMismatch = row.SchemaVersion != definition.SchemaVersion;
        var schemaHashMismatch = !string.IsNullOrWhiteSpace(row.SchemaHash)
                                 && !SameSchemaHash(row.SchemaHash, definition.SchemaHash);
        var legacyUnprovenSchema = string.IsNullOrWhiteSpace(row.SchemaHash);
        var hasSchemaDrift = schemaVersionMismatch || schemaHashMismatch || pathClassification.IsSchemaRemovedField || legacyUnprovenSchema;

        return new HistoryRowSensitivity(
            IsSensitive: pathClassification.IsSensitive,
            IsSchemaRemovedField: pathClassification.IsSchemaRemovedField,
            HasSchemaDrift: hasSchemaDrift,
            ResolvedNode: pathClassification.ResolvedNode);
    }

    /// <summary>
    /// Classifies a parsed logical path against the current definition schema.
    /// </summary>
    internal static PathSensitivityClassification ClassifyPath(ConfigurationDefinition? definition, LogicalPath path)
    {
        if (definition is null)
        {
            return new PathSensitivityClassification(IsSensitive: false, IsSchemaRemovedField: true, ResolvedNode: null);
        }

        var current = definition.Root;
        var inheritedSensitive = current.IsSensitive;
        foreach (var segment in path.Segments)
        {
            current = ResolveChild(current, segment);
            if (current is null)
            {
                return new PathSensitivityClassification(
                    IsSensitive: inheritedSensitive,
                    IsSchemaRemovedField: !inheritedSensitive,
                    ResolvedNode: null);
            }

            if (current.IsSensitive)
            {
                inheritedSensitive = true;
            }
        }

        var isSensitive = inheritedSensitive || HasSensitiveSubtree(current);
        return new PathSensitivityClassification(isSensitive, IsSchemaRemovedField: false, ResolvedNode: current);
    }

    /// <summary>
    /// Classifies a canonical logical path string against the current definition schema.
    /// </summary>
    internal static PathSensitivityClassification ClassifyPath(ConfigurationDefinition? definition, string logicalPath)
    {
        if (definition is null)
        {
            return new PathSensitivityClassification(IsSensitive: false, IsSchemaRemovedField: true, ResolvedNode: null);
        }

        try
        {
            return ClassifyPath(definition, LogicalPath.Parse(logicalPath));
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return new PathSensitivityClassification(IsSensitive: false, IsSchemaRemovedField: true, ResolvedNode: null);
        }
    }

    /// <summary>
    /// Determines whether a unified-version comparison entry exhibits schema drift against the current definition.
    /// </summary>
    internal static bool HasUnifiedVersionSchemaDrift(
        ConfigurationUnifiedVersionComparison comparison,
        ConfigurationUnifiedVersionDefinitionChange change,
        ConfigurationDefinition? definition)
    {
        return definition is null
               || !HasProvenUnifiedSide(comparison.Origin, change.DefinitionKey, change.OriginJson, definition)
               || !HasProvenUnifiedSide(comparison.Target, change.DefinitionKey, change.TargetJson, definition);
    }

    /// <summary>
    /// Determines whether a unified-version rollback target exhibits schema drift against the current definition.
    /// </summary>
    internal static bool HasUnifiedVersionSchemaDrift(
        ConfigurationUnifiedVersionApplyTarget target,
        ConfigurationDefinition? definition)
    {
        return definition is null
               || target.CurrentSchemaVersion != definition.SchemaVersion
               || !SameSchemaHash(target.CapturedSchemaHash, target.CurrentSchemaHash)
               || !SameSchemaHash(target.CurrentSchemaHash, definition.SchemaHash);
    }

    /// <summary>
    /// Compares two schema hashes using strict ordinal equality and requires both to be non-empty.
    /// </summary>
    internal static bool SameSchemaHash(string? left, string? right)
    {
        return !string.IsNullOrWhiteSpace(left)
               && !string.IsNullOrWhiteSpace(right)
               && string.Equals(left, right, StringComparison.Ordinal);
    }

    private static bool HasProvenUnifiedSide(
        ConfigurationUnifiedVersionSnapshot snapshot,
        string definitionKey,
        string? payload,
        ConfigurationDefinition definition)
    {
        var documents = snapshot.Definitions
            .Where(document => string.Equals(document.DefinitionKey, definitionKey, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (payload is null)
        {
            return documents.Length == 0;
        }

        return documents.Length == 1
               && documents[0].SchemaVersion == definition.SchemaVersion
               && SameSchemaHash(documents[0].SchemaHash, definition.SchemaHash)
               && string.Equals(documents[0].Json, payload, StringComparison.Ordinal);
    }
}

/// <summary>
/// Classification of a historical value row separating sensitivity from removed-field drift.
/// </summary>
internal readonly record struct HistoryRowSensitivity(
    bool IsSensitive,
    bool IsSchemaRemovedField,
    bool HasSchemaDrift,
    ConfigurationNodeDefinition? ResolvedNode);

/// <summary>
/// Classification of a logical path against the current definition schema.
/// </summary>
internal readonly record struct PathSensitivityClassification(
    bool IsSensitive,
    bool IsSchemaRemovedField,
    ConfigurationNodeDefinition? ResolvedNode);
