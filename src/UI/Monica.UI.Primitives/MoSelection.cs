namespace Monica.UI.Primitives;

/// <summary>One catalog entry. Key is a unique nonempty stable identifier, Label is localized display text.</summary>
public sealed record MoChoice<T>(string Key, string Label, T Value, bool Disabled = false);

/// <summary>
/// A local editable selection. Keep one instance per mounted combobox and replace the immutable choices
/// when labels, membership or availability change. The caller owns authorization and durable writes.
/// </summary>
public sealed class MoSelection<T>
{
    private IReadOnlyDictionary<string, MoChoice<T>> _byKey;

    /// <summary>Creates a draft for an optional previously selected key.</summary>
    public MoSelection(IReadOnlyList<MoChoice<T>> choices, string? selectedKey = null)
    {
        Choices = choices;
        _byKey = choices.ToDictionary(item => item.Key, StringComparer.Ordinal);
        Key = selectedKey;
        Label = Current?.Label ?? selectedKey ?? string.Empty;
    }

    /// <summary>The current immutable catalog, in display order.</summary>
    public IReadOnlyList<MoChoice<T>> Choices { get; private set; }

    /// <summary>The draft key. Retained if the catalog withdraws it.</summary>
    public string? Key { get; private set; }

    /// <summary>The last known display text, including for a withdrawn key.</summary>
    public string Label { get; private set; }

    /// <summary>The catalog entry for this draft, or null for an empty or removed choice.</summary>
    public MoChoice<T>? Current => Key is null ? null : _byKey.GetValueOrDefault(Key);

    /// <summary>Monotonic version of the draft and its catalog within this editor.</summary>
    public long Revision { get; private set; }

    /// <summary>Updates the immutable catalog. Reusing the same instance does not allocate new bindings.</summary>
    public void ReplaceChoices(IReadOnlyList<MoChoice<T>> choices)
    {
        if (ReferenceEquals(choices, Choices)) return;
        _byKey = choices.ToDictionary(item => item.Key, StringComparer.Ordinal);
        Choices = choices;
        Label = Current?.Label ?? Label;
        Revision++;
    }

    /// <summary>Restores an authoritative key, or clears it. Invalidates all outstanding versions.</summary>
    public void Reset(string? key)
    {
        Key = key;
        Label = Current?.Label ?? key ?? string.Empty;
        Revision++;
    }

    /// <summary>Applies a currently enabled choice at the specified version. Returns false on stale input.</summary>
    public bool TrySelect(string key, long revision)
    {
        if (revision != Revision || !_byKey.TryGetValue(key, out var item) || item.Disabled) return false;
        if (Key != key)
        {
            Key = key;
            Label = item.Label;
            Revision++;
        }
        return true;
    }

    /// <summary>Captures the exact enabled selection a commit refers to. Returns null if it must be reviewed.</summary>
    public MoChoice<T>? Capture(string? key, long revision) =>
        revision == Revision && key == Key && Current is { Disabled: false } choice ? choice : null;
}
