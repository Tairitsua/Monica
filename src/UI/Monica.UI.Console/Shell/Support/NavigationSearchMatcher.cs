using System.Globalization;

namespace Monica.UI.Shell.Support;

/// <summary>
/// Matches and ranks prepared navigation destinations without changing access or localization state.
/// </summary>
internal static class NavigationSearchMatcher
{
    private const CompareOptions COMPARISON_OPTIONS = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    /// <summary>
    /// Finds entries that contain every query word in their title, category, description, or registered route.
    /// Route searches accept either form of a destination with or without its leading slash.
    /// </summary>
    /// <param name="entries">The authorized, localized destinations in their preferred catalog order.</param>
    /// <param name="query">A whitespace-separated query. Empty queries preserve catalog order.</param>
    /// <param name="culture">The culture whose text comparisons apply to the localized metadata.</param>
    /// <param name="maximumResults">The result limit. Defaults to 30; zero and negative values return no results.</param>
    /// <returns>
    /// Matches ranked by title relevance before category, description, and route relevance.
    /// Equal scores preserve the original catalog order.
    /// </returns>
    internal static IReadOnlyList<NavigationSearchEntry> Search(
        IReadOnlyList<NavigationSearchEntry> entries,
        string? query,
        CultureInfo culture,
        int maximumResults = 30)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(culture);

        if (maximumResults <= 0 || entries.Count == 0)
        {
            return [];
        }

        var words = SplitWords(query);
        if (words.Count == 0)
        {
            return entries.Take(maximumResults).ToList().AsReadOnly();
        }

        var normalizedQuery = string.Join(' ', words);
        var matches = new List<(NavigationSearchEntry Entry, int Score, int Order)>();
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            var score = Score(entry, words, normalizedQuery, culture.CompareInfo);
            if (score >= 0)
            {
                matches.Add((entry, score, index));
            }
        }

        return matches
            .OrderByDescending(static match => match.Score)
            .ThenBy(static match => match.Order)
            .Take(maximumResults)
            .Select(static match => match.Entry)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>Splits a search query into non-empty whitespace-delimited terms.</summary>
    internal static IReadOnlyList<string> SplitWords(string? query) =>
        query?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>
    /// Splits display text into ordered plain and matched spans using the same culture-aware rules as search scoring.
    /// </summary>
    internal static IReadOnlyList<NavigationSearchTextSegment> Highlight(
        string? text,
        IReadOnlyList<string> words,
        CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(culture);

        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        if (words.Count == 0)
        {
            return [new NavigationSearchTextSegment(text, false)];
        }

        var compareInfo = culture.CompareInfo;
        var source = text.AsSpan();
        List<(int Start, int End)>? ranges = null;

        for (var wordIndex = 0; wordIndex < words.Count; wordIndex++)
        {
            var word = words[wordIndex];
            if (string.IsNullOrEmpty(word))
            {
                continue;
            }

            var wordSpan = word.AsSpan();
            var offset = 0;
            while (offset < source.Length)
            {
                var relative = compareInfo.IndexOf(source[offset..], wordSpan, COMPARISON_OPTIONS, out var matchLength);
                if (relative < 0)
                {
                    break;
                }

                if (matchLength <= 0)
                {
                    offset += relative + 1;
                    continue;
                }

                var start = offset + relative;
                var end = start + matchLength;
                ranges ??= [];
                ranges.Add((start, end));
                offset = end;
            }
        }

        if (ranges is null || ranges.Count == 0)
        {
            return [new NavigationSearchTextSegment(text, false)];
        }

        ranges.Sort(static (left, right) =>
        {
            var startCompare = left.Start.CompareTo(right.Start);
            return startCompare != 0 ? startCompare : right.End.CompareTo(left.End);
        });

        var segments = new List<NavigationSearchTextSegment>();
        var cursor = 0;
        var currentStart = ranges[0].Start;
        var currentEnd = ranges[0].End;

        for (var index = 1; index < ranges.Count; index++)
        {
            var next = ranges[index];
            if (next.Start <= currentEnd)
            {
                if (next.End > currentEnd)
                {
                    currentEnd = next.End;
                }
            }
            else
            {
                AppendRange(text, segments, ref cursor, currentStart, currentEnd);
                currentStart = next.Start;
                currentEnd = next.End;
            }
        }

        AppendRange(text, segments, ref cursor, currentStart, currentEnd);

        if (cursor < text.Length)
        {
            segments.Add(new NavigationSearchTextSegment(text[cursor..], false));
        }

        return segments;
    }

    private static void AppendRange(
        string text,
        List<NavigationSearchTextSegment> segments,
        ref int cursor,
        int start,
        int end)
    {
        if (start > cursor)
        {
            segments.Add(new NavigationSearchTextSegment(text[cursor..start], false));
        }

        segments.Add(new NavigationSearchTextSegment(text[start..end], true));
        cursor = end;
    }

    private static int Score(
        NavigationSearchEntry entry,
        IReadOnlyList<string> words,
        string query,
        CompareInfo comparison)
    {
        var score = 0;
        var route = "/" + entry.Item.Href.TrimStart('/');
        foreach (var word in words)
        {
            var titleIndex = comparison.IndexOf(entry.Title, word, COMPARISON_OPTIONS);
            if (titleIndex >= 0)
            {
                score += titleIndex == 0 ? 120 : 100;
            }
            else if (comparison.IndexOf(entry.CategoryBreadcrumb, word, COMPARISON_OPTIONS) >= 0)
            {
                score += 60;
            }
            else if (comparison.IndexOf(entry.Description, word, COMPARISON_OPTIONS) >= 0)
            {
                score += 30;
            }
            else if (comparison.IndexOf(route, word, COMPARISON_OPTIONS) >= 0)
            {
                score += 10;
            }
            else
            {
                return -1;
            }
        }

        if (comparison.Compare(entry.Title, query, COMPARISON_OPTIONS) == 0)
        {
            score += 1_000;
        }
        else if (comparison.IsPrefix(entry.Title, query, COMPARISON_OPTIONS))
        {
            score += 400;
        }
        else if (comparison.IndexOf(entry.Title, query, COMPARISON_OPTIONS) >= 0)
        {
            score += 200;
        }

        return score;
    }
}
