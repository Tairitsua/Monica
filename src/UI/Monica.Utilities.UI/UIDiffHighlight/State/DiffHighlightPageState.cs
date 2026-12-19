using Monica.UI.Diff;

namespace Monica.Utilities.UI.UIDiffHighlight.State;

/// <summary>
/// Owns the mutable state of the diff highlight page.
/// </summary>
internal sealed class DiffHighlightPageState
{
    internal const string CALCULATOR_ORIGINAL = """
public class Calculator
{
    public int Add(int a, int b)
    {
        return a + b;
    }

    public int Subtract(int a, int b)
    {
        return a - b;
    }

    public double Divide(int a, int b)
    {
        return (double)a / b;
    }
}
""";

    internal const string CALCULATOR_UPDATED = """
public class Calculator
{
    public int Add(int a, int b)
    {
        // Add input validation
        return a + b;
    }

    public int Subtract(int a, int b)
    {
        return a - b;
    }

    public int Multiply(int a, int b)
    {
        return a * b;
    }

    public double Divide(int a, int b)
    {
        if (b == 0) throw new DivideByZeroException("除数不能为零");
        return (double)a / b;
    }

    public double Power(double baseNum, double exponent)
    {
        return Math.Pow(baseNum, exponent);
    }
}
""";

    /// <summary>
    /// Gets the original text input.
    /// </summary>
    public string OriginText { get; set; } = string.Empty;

    /// <summary>
    /// Gets the updated text input.
    /// </summary>
    public string NewText { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the page should refresh automatically when text changes.
    /// </summary>
    public bool AutoRefresh { get; set; } = true;

    /// <summary>Immutable settings for the next request.</summary>
    public DiffOptions Options { get; set; } = new() { Mode = EDiffHighlightMode.Character };
}
