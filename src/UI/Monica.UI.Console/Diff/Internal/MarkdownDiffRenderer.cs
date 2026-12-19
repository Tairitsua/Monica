using System.Text;

namespace Monica.UI.Diff.Internal;

/// <summary>
/// Markdown diff renderer.
/// </summary>
internal static class MarkdownDiffRenderer
{

    /// <summary>
    /// Renders diff lines as Markdown.
    /// </summary>
    internal static string Render(IEnumerable<DiffLine> lines)
    {
        var markdown = new StringBuilder();

        // Use a diff fenced block so Markdown viewers can style the output.
        markdown.AppendLine("```diff");

        foreach (var line in lines)
        {
            markdown.AppendLine(RenderLine(line));
        }

        markdown.AppendLine("```");

        return markdown.ToString();
    }

    /// <summary>
    /// Renders a single diff line.
    /// </summary>
    private static string RenderLine(DiffLine line)
    {
        var symbol = GetLineTypeSymbol(line.Type);
        var content = GetLineContent(line);

        return $"{symbol} {content}";
    }

    /// <summary>
    /// Gets the display marker for a diff line type.
    /// </summary>
    private static string GetLineTypeSymbol(EDiffLineType type)
    {
        return type switch
        {
            EDiffLineType.Added => "+",
            EDiffLineType.Deleted => "-",
            EDiffLineType.Modified => "~",
            EDiffLineType.Unchanged => " ",
            _ => " "
        };
    }

    /// <summary>
    /// Gets the visible content for a diff line.
    /// </summary>
    private static string GetLineContent(DiffLine line)
    {
        return line.Type switch
        {
            EDiffLineType.Added => line.NewContent,
            EDiffLineType.Deleted => line.OldContent,
            EDiffLineType.Modified => $"{line.OldContent} -> {line.NewContent}",
            _ => line.NewContent ?? line.OldContent
        };
    }
}
