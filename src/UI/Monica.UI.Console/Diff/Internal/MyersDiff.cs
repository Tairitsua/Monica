namespace Monica.UI.Diff.Internal;

/// <summary>One unmatched interval in each input, using zero-based offsets.</summary>
internal readonly record struct Edit(int Old, int New, int Removed, int Added);

/// <summary>
/// Bidirectional Myers search on line identities or Unicode scalars. Only the two current
/// frontiers survive a split. All branches spend the same budget, including matching runs.
/// </summary>
internal sealed class MyersDiff(int budget, CancellationToken cancellationToken)
{
    private int _remaining = budget;
    private int[] _forward = [];
    private int[] _reverse = [];

    public List<Edit>? Compare(ReadOnlySpan<int> before, ReadOnlySpan<int> after)
    {
        if (_remaining < 0) return null;
        var edits = new List<Edit>();
        return Visit(before, after, 0, 0, edits) ? edits : null;
    }

    private bool Visit(ReadOnlySpan<int> a, ReadOnlySpan<int> b, int old, int updated, List<Edit> edits)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var prefix = a.CommonPrefixLength(b);
        a = a[prefix..];
        b = b[prefix..];
        old += prefix;
        updated += prefix;
        var suffix = 0;
        while (suffix < a.Length && suffix < b.Length && a[^(suffix + 1)] == b[^(suffix + 1)]) suffix++;
        a = a[..^suffix];
        b = b[..^suffix];
        _remaining -= prefix + suffix;
        if (_remaining < 0) return false;

        if (a.IsEmpty || b.IsEmpty)
        {
            if (a.IsEmpty && b.IsEmpty) return true;
            // A split inside a replacement can separate its deletions from its insertions.
            if (edits.Count != 0 && edits[^1] is var last && last.Old + last.Removed == old && last.New + last.Added == updated)
                edits[^1] = last with { Removed = last.Removed + a.Length, Added = last.Added + b.Length };
            else
                edits.Add(new(old, updated, a.Length, b.Length));
            return true;
        }

        if (!Bisect(a, b, out var x, out var y)) return false;
        return Visit(a[..x], b[..y], old, updated, edits)
            && Visit(a[x..], b[y..], old + x, updated + y, edits);
    }

    private bool Bisect(ReadOnlySpan<int> a, ReadOnlySpan<int> b, out int x, out int y)
    {
        var half = (a.Length + b.Length + 1) / 2;
        var center = half + 1;
        var size = 2 * center + 1;
        if (_forward.Length < size)
        {
            _forward = new int[size];
            _reverse = new int[size];
        }

        // The two searches first overlap on the forward pass for odd distances and
        // on the reverse pass for even distances. Coordinates on each frontier are
        // distances from its own corner. The matching diagonal is delta - k.
        var delta = a.Length - b.Length;
        var odd = (delta & 1) != 0;
        x = y = 0;
        for (var d = 0; d <= half; d++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var pass = 0; pass < 2; pass++)
            {
                var reverse = pass == 1;
                var current = reverse ? _reverse : _forward;
                var other = reverse ? _forward : _reverse;
                var otherDepth = reverse ? d : d - 1;
                for (var k = -d; k <= d; k += 2)
                {
                    if (--_remaining < 0) return false;
                    var index = center + k;
                    // At each depth only the opposite parity slots from the preceding
                    // depth are read. Both boundary diagonals have just one predecessor.
                    var i = d == 0 ? 0
                        : k == -d || (k != d && current[index - 1] < current[index + 1])
                            ? current[index + 1] : current[index - 1] + 1;
                    var j = i - k;
                    while (i < a.Length && j < b.Length &&
                           (reverse ? a[^(i + 1)] == b[^(j + 1)] : a[i] == b[j]))
                    {
                        if (--_remaining < 0) return false;
                        i++;
                        j++;
                    }
                    current[index] = i;
                    var opposite = delta - k;
                    if (reverse == odd || Math.Abs(opposite) > otherDepth || i + other[center + opposite] < a.Length)
                        continue;

                    x = reverse ? a.Length - i : i;
                    y = reverse ? b.Length - j : j;
                    return true;
                }
            }
        }

        throw new InvalidOperationException("The edit frontiers did not intersect.");
    }
}
