using System.Diagnostics;
using System.Text;
using Monica.UI.Diff.Internal;

namespace Monica.UI.Diff;

/// <summary>
/// Stateless in-process comparison. Across both documents the input limits are 2,000,000
/// UTF-16 code units and 40,000 lines. Matching and inline detail have independent work budgets.
/// </summary>
public sealed class DiffHighlightService : IDiffHighlight
{
    private const int MAX_INPUT = 2_000_000;
    private const int MAX_LINES = 40_000;
    private const int LINE_WORK = 4_000_000;
    private const int CHARACTER_WORK = 2_000_000;
    private const int MAX_DETAIL = 1_000;

    /// <inheritdoc />
    public Task<DiffResult> HighlightAsync(string oldText, string newText, DiffOptions? options = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Highlight(oldText, newText, options, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public DiffResult Highlight(string oldText, string newText, DiffOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (oldText.Length > MAX_INPUT - newText.Length) return DiffResult.TooLarge.Instance;
        var start = Stopwatch.GetTimestamp();
        var before = Split(oldText, MAX_LINES);
        if (before.Length > MAX_LINES) return DiffResult.TooLarge.Instance;
        var after = Split(newText, MAX_LINES - before.Length);
        if (before.Length + after.Length > MAX_LINES) return DiffResult.TooLarge.Instance;

        options ??= new();
        // Intern once per comparison so repeated long lines cost one integer comparison per step.
        var identities = new Dictionary<string, int>(options.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var edits = new MyersDiff(LINE_WORK, cancellationToken).Compare(Identify(before), Identify(after));
        if (edits is null) return DiffResult.TooLarge.Instance;

        var result = new List<DiffLine>(Math.Max(before.Length, after.Length));
        var detail = new MyersDiff(CHARACTER_WORK, cancellationToken);
        var limit = Math.Min(options.MaxCharacterDiffLength, MAX_DETAIL);
        var old = 0;
        var updated = 0;
        var added = 0;
        var deleted = 0;
        var modified = 0;
        foreach (var edit in edits)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CopyUnchanged(edit.Old);
            var oldEnd = edit.Old + edit.Removed;
            var newEnd = edit.New + edit.Added;
            if (options.Mode != EDiffHighlightMode.Line)
            {
                while (old < oldEnd && updated < newEnd)
                {
                    var left = before[old];
                    var right = after[updated];
                    var ranges = left.Length <= limit && right.Length <= limit
                        ? CharacterChanges(left, right, detail) : null;
                    if (ranges is { Count: > 0 })
                    {
                        result.Add(new(EDiffLineType.Modified, left, right, ++old, ++updated, ranges));
                        modified++;
                    }
                    else
                    {
                        Delete();
                        Add();
                    }
                }
            }
            while (old < oldEnd) Delete();
            while (updated < newEnd) Add();
        }
        CopyUnchanged(before.Length);
        cancellationToken.ThrowIfCancellationRequested();
        var statistics = new DiffStatistics(added, deleted, modified, result.Count - added - deleted - modified);
        return new DiffResult.Completed(result.AsReadOnly(), statistics, options, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);

        int[] Identify(string[] lines)
        {
            var ids = new int[lines.Length];
            for (var i = 0; i < lines.Length; i++)
            {
                var value = options.IgnoreWhitespace ? lines[i].Trim() : lines[i];
                if (!identities.TryGetValue(value, out var id))
                    identities.Add(value, id = identities.Count);
                ids[i] = id;
            }
            return ids;
        }

        void CopyUnchanged(int end)
        {
            while (old < end)
            {
                result.Add(new(EDiffLineType.Unchanged, before[old], after[updated], old + 1, updated + 1));
                old++;
                updated++;
            }
        }

        void Delete()
        {
            result.Add(new(EDiffLineType.Deleted, before[old], "", old + 1, 0));
            old++;
            deleted++;
        }

        void Add()
        {
            result.Add(new(EDiffLineType.Added, "", after[updated], 0, updated + 1));
            updated++;
            added++;
        }
    }

    private static string[] Split(string text, int remaining) => text.Length == 0
        ? [] : text.Split(["\r\n", "\r", "\n"], remaining + 1, StringSplitOptions.None);

    // Match scalar values so emoji sharing a high surrogate never produce half-character spans.
    // Readers still address each side by its original UTF-16 offsets.
    internal static IReadOnlyList<DiffCharacterRange>? CharacterChanges(string before, string after, MyersDiff search)
    {
        if (before.Length == 0 || after.Length == 0)
        {
            if (before.Length == after.Length) return [];
            var text = before.Length == 0 ? after : before;
            return [new(before.Length == 0 ? EDiffLineType.Added : EDiffLineType.Deleted, 0, text.Length, text)];
        }
        if (Math.Max(before.Length, after.Length) > MAX_DETAIL) return null;
        var edits = search.Compare(Scalars(before, out var left), Scalars(after, out var right));
        if (edits is null) return null;
        var ranges = new List<DiffCharacterRange>();
        foreach (var edit in edits)
        {
            if (edit.Removed > 0)
                Append(EDiffLineType.Deleted, before, left[edit.Old], left[edit.Old + edit.Removed]);
            if (edit.Added > 0)
                Append(EDiffLineType.Added, after, right[edit.New], right[edit.New + edit.Added]);
        }
        return ranges.AsReadOnly();

        void Append(EDiffLineType type, string text, int start, int end) =>
            ranges.Add(new(type, start, end - start, text[start..end]));
    }

    private static ReadOnlySpan<int> Scalars(string text, out int[] offsets)
    {
        var values = new int[text.Length];
        offsets = new int[text.Length + 1];
        var index = 0;
        var offset = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            offsets[index] = offset;
            values[index++] = rune.Value;
            offset += rune.Utf16SequenceLength;
        }
        offsets[index] = offset;
        return values.AsSpan(0, index);
    }
}
