using System.Globalization;

namespace Monica.AI.UI.Shared.Support;

/// <summary>Keeps in-progress integer input intact. Only an explicitly empty optional draft inherits a default.</summary>
internal sealed class IntegerDraft(int minimum = 1, int maximum = int.MaxValue, bool optional = false)
{
    public string Text { get; set; } = string.Empty;

    public int? Value
    {
        get => int.TryParse(Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && value >= minimum && value <= maximum ? value : null;
        set => Text = value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }

    public bool IsValid => (optional && Text.Length == 0) || Value.HasValue;
}
