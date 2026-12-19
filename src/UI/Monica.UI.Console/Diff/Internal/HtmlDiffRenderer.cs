using System.Text;
using System.Web;

namespace Monica.UI.Diff.Internal;

/// <summary>
/// HTML diff renderer with a GitHub-style table layout.
/// </summary>
internal static class HtmlDiffRenderer
{

    /// <summary>
    /// Renders diff lines as HTML.
    /// </summary>
    internal static string Render(IEnumerable<DiffLine> lines)
    {
        var html = new StringBuilder();

        html.AppendLine("<div class=\"diff-container\">");
        html.AppendLine(GetDefaultCssStyles());

        // Render the diff rows in a simple table layout.
        html.AppendLine("<table class=\"diff-table\">");

        foreach (var line in lines)
        {
            html.AppendLine(RenderLine(line));
        }

        html.AppendLine("</table>");
        html.AppendLine("</div>");

        return html.ToString();
    }

    /// <summary>
    /// Renders a single diff line as a table row.
    /// </summary>
    private static string RenderLine(DiffLine line)
    {
        var html = new StringBuilder();
        var lineClass = GetLineStyleClass(line.Type);
        var lineTypeSymbol = GetLineTypeSymbol(line.Type);

        html.AppendLine($"<tr class=\"{lineClass}\">");

        // Render old and new line numbers in separate columns.
        html.Append($"<td class=\"diff-line-number old-line-number\">");
        if (line.OldLineNumber > 0)
        {
            html.Append(line.OldLineNumber);
        }
        html.AppendLine("</td>");

        html.Append($"<td class=\"diff-line-number new-line-number\">");
        if (line.NewLineNumber > 0)
        {
            html.Append(line.NewLineNumber);
        }
        html.AppendLine("</td>");

        // Render the diff marker column.
        html.AppendLine($"<td class=\"diff-symbol\">{lineTypeSymbol}</td>");

        // Render the content column, including inline highlights for modifications.
        html.Append("<td class=\"diff-content\">");
        html.Append(RenderLineContent(line));
        html.AppendLine("</td>");

        html.AppendLine("</tr>");

        return html.ToString();
    }

    /// <summary>
    /// Renders the visible content for a diff line.
    /// </summary>
    private static string RenderLineContent(DiffLine line)
    {
        string content;

        switch (line.Type)
        {
            case EDiffLineType.Added:
                content = HttpUtility.HtmlEncode(line.NewContent);
                break;
            case EDiffLineType.Deleted:
                content = HttpUtility.HtmlEncode(line.OldContent);
                break;
            case EDiffLineType.Modified:
                content = RenderModifiedLineContent(line);
                break;
            default:
                content = HttpUtility.HtmlEncode(line.NewContent ?? line.OldContent);
                break;
        }

        return content;
    }

    /// <summary>
    /// Renders a modified line with character-level highlights.
    /// </summary>
    private static string RenderModifiedLineContent(DiffLine line)
    {
        if (line.CharacterDiffs == null || !line.CharacterDiffs.Any())
        {
            return HttpUtility.HtmlEncode(line.NewContent);
        }

        var html = new StringBuilder();
        var newContent = line.NewContent;
        var oldContent = line.OldContent;

        // Render the old content with deleted segments emphasized.
        html.Append("<div class=\"diff-old-content\">");
        int oldPos = 0;

        foreach (var charDiff in line.CharacterDiffs.Where(d => d.Type == EDiffLineType.Deleted))
        {
            // Write unchanged text before the next deleted span.
            if (oldPos < charDiff.Start)
            {
                html.Append(HttpUtility.HtmlEncode(oldContent.Substring(oldPos, charDiff.Start - oldPos)));
            }

            // Highlight the deleted span.
            html.Append($"<span class=\"diff-deleted-char\">");
            html.Append(HttpUtility.HtmlEncode(charDiff.Content));
            html.Append("</span>");

            oldPos = charDiff.Start + charDiff.Length;
        }

        // Append any unchanged suffix after the last deleted span.
        if (oldPos < oldContent.Length)
        {
            html.Append(HttpUtility.HtmlEncode(oldContent.Substring(oldPos)));
        }

        html.AppendLine("</div>");

        // Render the new content with added segments emphasized.
        html.Append("<div class=\"diff-new-content\">");
        int newPos = 0;

        foreach (var charDiff in line.CharacterDiffs.Where(d => d.Type == EDiffLineType.Added))
        {
            // Write unchanged text before the next added span.
            if (newPos < charDiff.Start)
            {
                html.Append(HttpUtility.HtmlEncode(newContent.Substring(newPos, charDiff.Start - newPos)));
            }

            // Highlight the added span.
            html.Append($"<span class=\"diff-added-char\">");
            html.Append(HttpUtility.HtmlEncode(charDiff.Content));
            html.Append("</span>");

            newPos = charDiff.Start + charDiff.Length;
        }

        // Append any unchanged suffix after the last added span.
        if (newPos < newContent.Length)
        {
            html.Append(HttpUtility.HtmlEncode(newContent.Substring(newPos)));
        }

        html.Append("</div>");

        return html.ToString();
    }

    /// <summary>
    /// Gets the CSS class for the current diff line type.
    /// </summary>
    private static string GetLineStyleClass(EDiffLineType type)
    {
        return type switch
        {
            EDiffLineType.Added => "diff-added",
            EDiffLineType.Deleted => "diff-deleted",
            EDiffLineType.Modified => "diff-modified",
            EDiffLineType.Unchanged => "diff-unchanged",
            _ => "diff-unchanged"
        };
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
    /// Gets the built-in CSS used by the HTML renderer.
    /// </summary>
    private static string GetDefaultCssStyles()
    {
        return @"
<style>
.diff-container {
    font-family: var(--mo-font-family-mono);
    font-size: 12px;
    line-height: 1.4;
    border: 1px solid var(--mo-color-divider);
    border-radius: 8px;
    overflow: hidden;
}

.diff-table {
    width: 100%;
    border-collapse: collapse;
    background-color: var(--mo-color-surface);
}

.diff-table tr:hover {
    background-color: var(--mo-color-hover);
}

.diff-line-number {
    width: 40px;
    padding: 2px 8px;
    text-align: right;
    color: var(--mo-color-text-muted);
    background-color: var(--mo-color-surface-muted);
    border-right: 1px solid var(--mo-color-divider);
    user-select: none;
    vertical-align: top;
}

.diff-symbol {
    width: 20px;
    padding: 2px 8px;
    text-align: center;
    font-weight: bold;
    user-select: none;
    vertical-align: top;
}

.diff-content {
    padding: 2px 8px;
    white-space: pre;
    vertical-align: top;
}

.diff-added {
    background-color: var(--mo-color-state-success-soft-background);
}

.diff-added .diff-symbol {
    color: var(--mo-color-state-success-soft-text);
    background-color: var(--mo-color-state-success-soft-background);
}

.diff-deleted {
    background-color: var(--mo-color-state-error-soft-background);
}

.diff-deleted .diff-symbol {
    color: var(--mo-color-state-error-soft-text);
    background-color: var(--mo-color-state-error-soft-background);
}

.diff-modified {
    background-color: var(--mo-color-state-warning-soft-background);
}

.diff-modified .diff-symbol {
    color: var(--mo-color-state-warning-soft-text);
    background-color: var(--mo-color-state-warning-soft-background);
}

.diff-unchanged {
    background-color: var(--mo-color-surface);
}

.diff-added-char {
    background-color: var(--mo-color-success);
    color: var(--mo-color-on-success);
    font-weight: bold;
}

.diff-deleted-char {
    background-color: var(--mo-color-error);
    color: var(--mo-color-on-error);
    font-weight: bold;
    text-decoration: line-through;
}

.diff-old-content {
    opacity: 0.7;
}

.diff-new-content {
    margin-top: 2px;
}
</style>";
    }
}
