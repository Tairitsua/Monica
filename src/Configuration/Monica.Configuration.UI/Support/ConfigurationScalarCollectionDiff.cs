using System.Text.Json;
using System.Text.Json.Nodes;
using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationScalarCollectionDiff
{
    public static IReadOnlyList<ConfigurationScalarListDiffItem> BuildListItems(
        string? currentJson,
        string? originalJson,
        ConfigurationNodeDefinition itemNode)
    {
        var originalEntries = ReadListEntries(originalJson, itemNode);
        var currentEntries = ReadListEntries(currentJson, itemNode);
        return BuildListItems(currentEntries, originalEntries);
    }

    public static IReadOnlyList<ConfigurationScalarDictionaryDiffItem> BuildDictionaryItems(
        string? currentJson,
        string? originalJson,
        ConfigurationNodeDefinition valueNode)
    {
        var originalEntries = ReadDictionaryEntries(originalJson, valueNode);
        var currentEntries = ReadDictionaryEntries(currentJson, valueNode);
        var originalByKey = originalEntries.ToDictionary(static entry => entry.Key, StringComparer.Ordinal);
        var currentKeys = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ConfigurationScalarDictionaryDiffItem>();

        foreach (var entry in currentEntries)
        {
            currentKeys.Add(entry.Key);
            result.Add(originalByKey.TryGetValue(entry.Key, out var originalEntry)
                ? new ConfigurationScalarDictionaryDiffItem(entry.Key, entry.DisplayValue, originalEntry.Key, originalEntry.StoredJson, IsDeleted: false)
                : new ConfigurationScalarDictionaryDiffItem(entry.Key, entry.DisplayValue, OriginalKey: null, OriginalStoredJson: null, IsDeleted: false));
        }

        foreach (var originalEntry in originalEntries.Where(entry => !currentKeys.Contains(entry.Key)))
        {
            result.Add(new ConfigurationScalarDictionaryDiffItem(
                originalEntry.Key,
                originalEntry.DisplayValue,
                originalEntry.Key,
                originalEntry.StoredJson,
                IsDeleted: true));
        }

        return result;
    }

    private static IReadOnlyList<ConfigurationScalarListDiffItem> BuildListItems(
        IReadOnlyList<ScalarCollectionEntry> currentEntries,
        IReadOnlyList<ScalarCollectionEntry> originalEntries)
    {
        var result = new List<ConfigurationScalarListDiffItem>();
        // Lists have no persistent item keys. Keep matching ends and compare the edited range by position.
        var commonLength = Math.Min(originalEntries.Count, currentEntries.Count);
        var start = 0;
        while (start < commonLength && currentEntries[start].StoredJson == originalEntries[start].StoredJson)
        {
            result.Add(CreateCurrentListItem(currentEntries[start], originalEntries[start]));
            start++;
        }

        var suffix = 0;
        while (suffix < commonLength - start &&
               originalEntries[^(suffix + 1)].StoredJson == currentEntries[^(suffix + 1)].StoredJson)
        {
            suffix++;
        }

        AddListGapItems(result, currentEntries, originalEntries, start, originalEntries.Count - suffix, start, currentEntries.Count - suffix);
        for (var i = suffix; i > 0; i--)
        {
            result.Add(CreateCurrentListItem(currentEntries[^i], originalEntries[^i]));
        }
        return result;
    }

    private static void AddListGapItems(
        List<ConfigurationScalarListDiffItem> result,
        IReadOnlyList<ScalarCollectionEntry> currentEntries,
        IReadOnlyList<ScalarCollectionEntry> originalEntries,
        int originalStart,
        int originalEnd,
        int currentStart,
        int currentEnd)
    {
        // Equal-size gaps are treated as item edits; remaining current entries are additions and remaining original entries are deletions.
        var pairedCount = Math.Min(originalEnd - originalStart, currentEnd - currentStart);
        for (var offset = 0; offset < pairedCount; offset++)
        {
            result.Add(CreateCurrentListItem(
                currentEntries[currentStart + offset],
                originalEntries[originalStart + offset]));
        }

        for (var currentIndex = currentStart + pairedCount; currentIndex < currentEnd; currentIndex++)
        {
            result.Add(new ConfigurationScalarListDiffItem(currentEntries[currentIndex].DisplayValue, OriginalStoredJson: null, IsDeleted: false));
        }

        for (var originalIndex = originalStart + pairedCount; originalIndex < originalEnd; originalIndex++)
        {
            var originalEntry = originalEntries[originalIndex];
            result.Add(new ConfigurationScalarListDiffItem(originalEntry.DisplayValue, originalEntry.StoredJson, IsDeleted: true));
        }
    }

    private static ConfigurationScalarListDiffItem CreateCurrentListItem(
        ScalarCollectionEntry currentEntry,
        ScalarCollectionEntry originalEntry)
    {
        return new ConfigurationScalarListDiffItem(currentEntry.DisplayValue, originalEntry.StoredJson, IsDeleted: false);
    }

    private static IReadOnlyList<ScalarCollectionEntry> ReadListEntries(
        string? json,
        ConfigurationNodeDefinition itemNode)
    {
        if (ParseJson(json) is not JsonArray array)
        {
            return [];
        }

        return array.Select(item =>
        {
            var displayValue = ReadScalarDisplayValue(item, itemNode);
            return new ScalarCollectionEntry(displayValue, item?.ToJsonString() ?? "null");
        }).ToList();
    }

    private static IReadOnlyList<ScalarDictionaryEntry> ReadDictionaryEntries(
        string? json,
        ConfigurationNodeDefinition valueNode)
    {
        if (ParseJson(json) is not JsonObject jsonObject)
        {
            return [];
        }

        return jsonObject.Select(pair =>
        {
            var displayValue = ReadScalarDisplayValue(pair.Value, valueNode);
            return new ScalarDictionaryEntry(pair.Key, displayValue, pair.Value?.ToJsonString() ?? "null");
        }).ToList();
    }

    private static JsonNode? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ReadScalarDisplayValue(JsonNode? node, ConfigurationNodeDefinition schema)
    {
        if (node is null)
        {
            return string.Empty;
        }

        using var document = JsonDocument.Parse(node.ToJsonString());
        var value = document.RootElement.ValueKind switch
        {
            JsonValueKind.String => document.RootElement.GetString() ?? string.Empty,
            JsonValueKind.Number => document.RootElement.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => string.Empty,
            _ => document.RootElement.GetRawText()
        };
        return ConfigurationScalarValueCodec.NormalizeDisplayValue(schema, value);
    }

    private sealed record ScalarCollectionEntry(string DisplayValue, string? StoredJson);

    private sealed record ScalarDictionaryEntry(string Key, string DisplayValue, string? StoredJson);
}

internal sealed record ConfigurationScalarListDiffItem(string DisplayValue, string? OriginalStoredJson, bool IsDeleted);

internal sealed record ConfigurationScalarDictionaryDiffItem(
    string Key,
    string DisplayValue,
    string? OriginalKey,
    string? OriginalStoredJson,
    bool IsDeleted);
