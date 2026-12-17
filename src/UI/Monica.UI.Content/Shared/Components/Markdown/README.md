# Monica Markdown renderer

The `Monica.UI.Content` package owns this renderer and its browser assets. For host composition, stylesheet registration, security policy and catalog integration, see the [Markdown component contract](../../../../../../skills/monica-ui-components/references/markdown.md).

## Components

- `MoMarkdown.razor` owns style selection and document-aware asset URL resolution.
- `MoMarkdownRenderer.cs` owns the cached Markdig document, block and inline rendering, and heading notifications. Its protected child-block traversal hook also supports source-range wrappers in the RAG reader.
- `MoMarkdownProps` configures links and heading/body typography; `MoMarkdownStyling` controls table presentation, link underlines, and code copy commands.
- `MoMarkdownCodeBlock.razor` and `MoCodeSyntaxHighlighter.cs` render semantic syntax tokens directly from the source text. Unsupported languages remain plain text.
- `MoMarkdownInlineCode.cs` and `MoMarkdownCopyButton.razor` make recognizable file paths copyable without modifying link labels or raw HTML spans.
- `MoMarkdownMermaidBlock.razor` and `MoMarkdownMermaidViews.razor` render single and named diagram views using the packaged offline Mermaid runtime.

## Style ownership

The package entry point `wwwroot/css/mo-content.css` imports the Markdown stylesheets. Only hosts that render Content need these assets.

| File | Responsibility |
| --- | --- |
| `MoMarkdown.razor.css` | Scoped host containment |
| `wwwroot/css/markdown/mo-markdown-default.css` | Shared native Markdown structure and default prose style |
| `wwwroot/css/markdown/mo-markdown-code.css` | Code block geometry, copy actions, semantic syntax colors and fenced figures |
| `wwwroot/css/markdown/mo-markdown-hermes-teal.css`, `mo-markdown-vibe-usage-matrix.css` | Current theme-specific Markdown overrides |
| `MoMarkdownMermaidBlock.razor.css`, `MoMarkdownMermaidViews.razor.css` | Diagram presentation |
| `wwwroot/js/mo-markdown.js` | On-demand clipboard writes and focus restoration |
| `wwwroot/js/mo-markdown-mermaid.js` | Theme-dependent SVG diagram rendering and reader interaction |

Normal and chunk rendering share the same body structure and semantic color roles. The syntax color contract is `--mo-code-text`, `--mo-code-background`, `--mo-code-keyword`, `--mo-code-type`, `--mo-code-function`, `--mo-code-number`, `--mo-code-string`, `--mo-code-comment`, and `--mo-code-meta`. Custom themes receive adaptive defaults and can override these tokens under both `:root[data-theme="<token>-<mode>"]` and `.mo-theme-<token>-<mode>` to cover portaled dialogs.

### Prose styles and theme overrides

`StyleKey` selects a Markdown presentation style independently of the active application theme. The default host class is `.mo-markdown-style-default`. Define another style in a packaged stylesheet and load it after `mo-content.css` before using `StyleKey="editorial"`.

```css
.mo-markdown-style-editorial .mo-markdown-body {
    max-width: 72ch;
    margin-inline: auto;
    font-size: 1rem;
    line-height: 1.9;
}

.mo-markdown-style-editorial .mo-markdown-body blockquote {
    border-inline-start-color: var(--mo-color-accent);
}

:root[data-theme="hermes-teal-light"] .mo-markdown-style-editorial,
:root[data-theme="hermes-teal-dark"] .mo-markdown-style-editorial,
.mo-theme-hermes-teal-light .mo-markdown-style-editorial,
.mo-theme-hermes-teal-dark .mo-markdown-style-editorial {
    --mo-markdown-accent: var(--mo-color-accent);
}
```

For a page-local override, wrap the component in a native element and use CSS isolation's `::deep` to cross the component boundary:

```razor
<div class="article-preview">
    <MoMarkdown Value="@content" />
</div>
```

```css
.article-preview ::deep .mo-markdown-body {
    max-width: 78ch;
    margin-inline: auto;
}

.article-preview ::deep .mo-markdown-body h1 {
    font-size: 2.4rem;
}
```

Use these stable selectors when customizing native Markdown:

- `.mo-markdown-body`, including `h1` through `h6`, `p`, `ul`, `ol`, `blockquote`, `img`, and `table`.
- `.mo-markdown-body :not(pre) > code` for inline code.
- `.mo-markdown-code-block` and `code.mo-code-block-code` for fenced or indented code.
- `.mo-code-tok--keyword` and its semantic counterparts for syntax colors.
- `.mo-markdown-fence`, `.mo-markdown-details`, and `.mo-markdown-mermaid-surface` for specialized block presentation.
