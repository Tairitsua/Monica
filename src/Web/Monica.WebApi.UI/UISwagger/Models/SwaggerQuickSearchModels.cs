using System.Globalization;
using Monica.WebApi.UI.UISwagger.Services;

namespace Monica.WebApi.UI.UISwagger.Models;

/// <summary>Category of an entry surfaced in the OpenAPI workbench quick search palette.</summary>
public enum SwaggerQuickSearchKind
{
    Api = 1,
    Schema = 2,
    Page = 3
}

/// <summary>Destination selected from the OpenAPI workbench quick search palette.</summary>
public sealed record SwaggerQuickSearchSelection(
    SwaggerQuickSearchKind Kind,
    string Document,
    string Key);

/// <summary>Indexed searchable entry prepared once when the quick search dialog opens.</summary>
public sealed record SwaggerQuickSearchEntry(
    SwaggerQuickSearchKind Kind,
    string Title,
    string Detail,
    string Document,
    string Key,
    string? Method = null,
    string? Icon = null,
    string? RawIdentifier = null);

/// <summary>Ordered plain or matched text span used to highlight quick search hits.</summary>
public readonly record struct SwaggerQuickSearchTextSegment(string Text, bool Highlighted);

/// <summary>Filters, ranks, and highlights workbench quick search entries across documents, schemas, and shell pages.</summary>
public static class SwaggerQuickSearchMatcher
{
    private const CompareOptions COMPARISON_OPTIONS = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    /// <summary>Splits a search query into non-empty whitespace-delimited terms.</summary>
    public static IReadOnlyList<string> SplitWords(string? query) =>
        query?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>Returns ranked entries matching every query word across title, path/detail, document, method, or raw schema id.</summary>
    public static IReadOnlyList<SwaggerQuickSearchEntry> Filter(
        IReadOnlyList<SwaggerQuickSearchEntry> entries,
        string? query,
        CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(culture);

        var words = SplitWords(query);
        if (words.Count == 0)
            return entries;

        var normalizedQuery = string.Join(' ', words);
        var compare = culture.CompareInfo;
        var matches = new List<(SwaggerQuickSearchEntry Entry, int Score, int Order)>();
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            var score = Score(entry, words, normalizedQuery, compare);
            if (score >= 0)
                matches.Add((entry, score, index));
        }

        return matches
            .OrderByDescending(static match => match.Score)
            .ThenBy(static match => match.Order)
            .Select(static match => match.Entry)
            .ToArray();
    }

    /// <summary>Splits text into plain and highlighted spans matching the active query words.</summary>
    public static IReadOnlyList<SwaggerQuickSearchTextSegment> Highlight(
        string? text,
        IReadOnlyList<string> words,
        CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(culture);

        if (string.IsNullOrEmpty(text))
            return [];
        if (words.Count == 0)
            return [new SwaggerQuickSearchTextSegment(text, false)];

        var compare = culture.CompareInfo;
        var source = text.AsSpan();
        List<(int Start, int End)>? ranges = null;

        for (var wordIndex = 0; wordIndex < words.Count; wordIndex++)
        {
            var word = words[wordIndex];
            if (string.IsNullOrEmpty(word)) continue;

            var wordSpan = word.AsSpan();
            var offset = 0;
            while (offset < source.Length)
            {
                var relative = compare.IndexOf(source[offset..], wordSpan, COMPARISON_OPTIONS, out var matchLength);
                if (relative < 0) break;
                if (matchLength <= 0) { offset += relative + 1; continue; }

                var start = offset + relative;
                var end = start + matchLength;
                ranges ??= [];
                ranges.Add((start, end));
                offset = end;
            }
        }

        if (ranges is null || ranges.Count == 0)
            return [new SwaggerQuickSearchTextSegment(text, false)];

        ranges.Sort(static (left, right) =>
        {
            var compareStart = left.Start.CompareTo(right.Start);
            return compareStart != 0 ? compareStart : right.End.CompareTo(left.End);
        });

        var segments = new List<SwaggerQuickSearchTextSegment>();
        var cursor = 0;
        var currentStart = ranges[0].Start;
        var currentEnd = ranges[0].End;
        for (var index = 1; index < ranges.Count; index++)
        {
            var next = ranges[index];
            if (next.Start <= currentEnd)
            {
                if (next.End > currentEnd) currentEnd = next.End;
            }
            else
            {
                Append(text, segments, ref cursor, currentStart, currentEnd);
                currentStart = next.Start;
                currentEnd = next.End;
            }
        }

        Append(text, segments, ref cursor, currentStart, currentEnd);
        if (cursor < text.Length)
            segments.Add(new SwaggerQuickSearchTextSegment(text[cursor..], false));

        return segments;
    }

    /// <summary>Builds flat searchable entries for all currently loaded documents.</summary>
    public static List<SwaggerQuickSearchEntry> BuildDocumentEntries(IEnumerable<SwaggerDocumentSnapshot> snapshots)
    {
        var entries = new List<SwaggerQuickSearchEntry>();
        foreach (var snapshot in snapshots)
        {
            if (snapshot.Document is not { } doc) continue;
            foreach (var op in doc.Operations)
            {
                entries.Add(new SwaggerQuickSearchEntry(
                    SwaggerQuickSearchKind.Api,
                    op.Title,
                    op.IsDocumentationOnly ? $"{op.HubRoute} · {op.HubMethod}" : op.Path,
                    snapshot.Name,
                    op.OperationKey,
                    op.Method,
                    RawIdentifier: op.OperationId));
            }
            foreach (var schemaName in doc.Schemas.Keys.OrderBy(static name => name, StringComparer.Ordinal))
            {
                entries.Add(new SwaggerQuickSearchEntry(
                    SwaggerQuickSearchKind.Schema,
                    SwaggerDocumentProjector.FormatSchemaDisplayName(schemaName),
                    doc.Title,
                    snapshot.Name,
                    schemaName,
                    RawIdentifier: schemaName));
            }
        }
        return entries;
    }

    private static void Append(string text, List<SwaggerQuickSearchTextSegment> segments, ref int cursor, int start, int end)
    {
        if (start > cursor)
            segments.Add(new SwaggerQuickSearchTextSegment(text[cursor..start], false));
        segments.Add(new SwaggerQuickSearchTextSegment(text[start..end], true));
        cursor = end;
    }

    private static int Score(
        SwaggerQuickSearchEntry entry,
        IReadOnlyList<string> words,
        string normalizedQuery,
        CompareInfo compare)
    {
        var score = 0;
        foreach (var word in words)
        {
            var titleIndex = compare.IndexOf(entry.Title, word, COMPARISON_OPTIONS);
            if (titleIndex >= 0)
            {
                score += titleIndex == 0 ? 120 : 100;
                continue;
            }
            if (compare.IndexOf(entry.Detail, word, COMPARISON_OPTIONS) >= 0)
            {
                score += 75;
                continue;
            }
            if (!string.IsNullOrEmpty(entry.Method) && compare.IndexOf(entry.Method, word, COMPARISON_OPTIONS) >= 0)
            {
                score += 50;
                continue;
            }
            if (!string.IsNullOrEmpty(entry.RawIdentifier) && compare.IndexOf(entry.RawIdentifier, word, COMPARISON_OPTIONS) >= 0)
            {
                score += 45;
                continue;
            }
            if (!string.IsNullOrEmpty(entry.Document) && compare.IndexOf(entry.Document, word, COMPARISON_OPTIONS) >= 0)
            {
                score += 25;
                continue;
            }
            return -1;
        }

        if (compare.Compare(entry.Title, normalizedQuery, COMPARISON_OPTIONS) == 0 ||
            compare.Compare(entry.Detail, normalizedQuery, COMPARISON_OPTIONS) == 0)
            score += 1_000;
        else if (compare.IsPrefix(entry.Title, normalizedQuery, COMPARISON_OPTIONS) ||
                 compare.IsPrefix(entry.Detail, normalizedQuery, COMPARISON_OPTIONS))
            score += 400;
        else if (compare.IndexOf(entry.Title, normalizedQuery, COMPARISON_OPTIONS) >= 0 ||
                 compare.IndexOf(entry.Detail, normalizedQuery, COMPARISON_OPTIONS) >= 0)
            score += 200;

        return score;
    }
}
