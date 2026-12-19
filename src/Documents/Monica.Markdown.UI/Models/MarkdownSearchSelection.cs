using Monica.Markdown.Models;

namespace Monica.Markdown.UI.Models;

internal sealed record MarkdownSearchSelection(MarkdownDocumentSearchResult Result, string Query);
