namespace Monica.UI.Shared.Components.Visual;

/// <summary>One contiguous fact in a shared fact grid: a short label, a light 24px value, and an optional unit.</summary>
public sealed record MoFact(string Label, string Value, string? Unit = null)
{
    /// <summary>Gets the optional role of the swatch that precedes the label.</summary>
    public MoVisualRole? Role { get; init; }

    /// <summary>Gets the optional secondary reading shown below the primary value, such as an exact raw duration.</summary>
    public string? Detail { get; init; }
}
