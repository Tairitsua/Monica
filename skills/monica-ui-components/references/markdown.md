# Render and publish Markdown documents

Reference `Monica.Markdown` for the catalog and `Monica.Markdown.UI` for the document browser. The catalog needs no event bus. Reference `Monica.EventBus` directly for messaging.

Use `MoMarkdown` for embedded Markdown and Mermaid diagrams, or register `AddMarkdown()` and `AddMarkdownUI()` for searchable filesystem document libraries at `/markdown-docs`.

## Register document libraries and Markdown UI

`AddMarkdown()` registers the document catalog, fuzzy search, and `MarkdownFacade`. Add discovery roots with `AddDocumentGroup(key, title, basePath)`, and call `AddMarkdownUI()` for `/markdown-docs` and local image serving (requires a Web host with `app.UseMonica()` and `app.MapMonica()`):

```csharp
builder.AddMonica(monica =>
{
    monica.AddMarkdown()
        .AddDocumentGroup("handbook", "Handbook", "docs/handbook")
        .EnableMultilingualDocuments();
    monica.AddMarkdownUI(options => options.EnableMinimalApi = true);
});
```

- The catalog discovers `.md`/`.markdown`, parses front matter, and excludes common build/tool folders (`AddExcludedFolders` extends; `WithExcludedFolders` replaces). `EnableMultilingualDocuments()` maps top-level supported culture folders (`en-US`, `zh-CN`) as language roots.
- Programmatic callers use `MarkdownFacade` (`GetAllDocumentGroupsAsync`, `GetDocumentTreeAsync`, `GetDocumentContentAsync`, `SearchDocumentsAsync`, `RefreshGroupAsync`, `RefreshAllAsync`), checking `Result` before reading `Data`. Search defaults to fuzzy matching, min length `2`, max `50` results, and `180` preview characters.

For a recorded source path, use `group.FindBySourcePath("en-US/guide.md")`. It returns the first case-insensitive match in that scan. Obtain the current group again after refresh. For a viewer path, use `group.FindDocument("guide.md", "en-US")`.

## Embed Markdown and inspect diagrams

Markdown is always available through `monica.AddUI()` (see `$monica-infra-ui`, `references/application-hosting.md`). Render `MoMarkdown` with raw Markdown:

````razor
@using Monica.UI.Shared.Components.Markdown

<MoMarkdown Value="@DIAGRAM" />

@code {
    private const string DIAGRAM = """
        ```mermaid
        flowchart LR
            A["Source"] --> B["Transform"] --> C["Delivery"]
        ```
        """;
}
````

- `EnableMermaid` defaults to `true`, using the offline packaged Mermaid runtime (ELK layout for flowcharts) and active Monica theme. Every diagram includes an immersive zoom/pan/fit reader (5%–800%, `F` to fit, `0` to reset, `Escape` to close). Select an unbound flowchart node in the reader to inspect its alias and label.
- The Markdown library sets `FrameMermaidReader` for a labeled inline preview and a centered reader with a grid canvas. The zoom range is normally 15%–800%. The lower bound follows the fitted scale when a large diagram needs more room.
- Use [named diagram views](mermaid-views.md) for tabbed diagrams and explanations. `MoMarkdownProps` controls link resolution and heading/body typography; `MoMarkdownStyling` controls tables, underlines, and copy actions.
- `FencedCodeCopyLabel` shows the language and localized copy command above ordinary fences. Otherwise `Styling.CodeBlock.CopyButton` (default true) controls copying. Common source/configuration languages are highlighted; unknown languages stay plain text.
- Set `--mo-markdown-inline-code-foreground` to customize inline code color (default: theme primary).
- `DisableHtml` defaults to `true`. Raw HTML appears as text. Resolved Markdown links and images accept relative references and HTTP(S) URLs. Other destinations keep only their labels or alt text. Set `DisableHtml="false"` only for host-controlled documents, as the `/markdown-docs` catalog does. This permits unsanitized HTML and links such as `mailto:`.
- `LinkTemplate` receives the authored URL and formatted label before resolution. Validate destinations in the template or return null for ordinary rendering. `OnLinkClick` receives the permitted, resolved URL. Otherwise HTTP(S) links open in a new tab unless `Props.Link.DisableTargetBlank` is true.
- `HeadingsChanged` includes authored anchor aliases. Custom pipelines should omit automatic identifiers to retain that distinction.

### Open application details from flowchart nodes

Pass `MermaidNodes` (`IDictionary<string, MoMermaidNode>`) and `MermaidNodeActivated` (`EventCallback<string>`) to turn bound ASCII flowchart aliases (`[A-Za-z][A-Za-z0-9_]*`) into keyboard-accessible buttons with optional icons and kind tooltips. Resolve the returned alias against your binding map (not the visible label), and keep an adjacent accessible list. Mermaid always runs with `securityLevel: strict`; do not author raw `click` callbacks in Markdown.

## Viewer navigation and panes

`/markdown-docs` uses `MarkdownViewerLocation(group, document, fragment, culture).ToRelativeUri()` for shareable URLs. Relative `.md` links rewrite automatically to the viewer route while keeping document language independent of shell UI culture.

```csharp
using Monica.Markdown.UI.UIMarkdown.Models;

var href = new MarkdownViewerLocation(
    "handbook", "getting-started.md", "installation", "en-US").ToRelativeUri();
```

- The bare route opens the first scanner-ordered document in the first library without a blocking fault. Use `view=atlas` for the library inventory, folders, recent documents, and translation parity across detected languages.
- The URL stores the tree filter in `q`, the section in the fragment (including authored {#id} anchors), and the selected search match in `hit`. Changing document language keeps the logical path and offers translations that exist.
- Rescan failure retains the last accepted catalog. The snapshot time records the last successful catalog read in the current visit.
- A tree read failure keeps articles available from the accepted catalog and puts Retry in the library rail. Path and language-layout faults show the affected paths and offer path copying and a rescan.
- The shell scrolls the article. With at least 560px of viewport height, the library pins at 760px of workspace width and the outline at 1020px when headings exist. Smaller workspaces use temporary drawers.
- When embedding viewer subcomponents directly, keep pane visibility and load/error state page-owned: wire sidebar/search/language/outline toggles on `DocumentViewerToolbar`, pass the full catalog `Document` to `DocumentMetadataPanel` (which renders non-reserved front-matter fields as chips), and keep one visible `DocumentLibrarySwitcher` per composition.

## Local image assets

`EnableLocalImageAssetEndpoint` defaults to `true`, but serving requires Minimal APIs enabled (`ModuleMarkdownUIOption.EnableMinimalApi = true` or host `EnableMinimalApiByDefault = true`).

- Mapped at `/markdown-ui/assets/{groupKey}` (configurable via `AssetEndpointBasePath`), allowing `.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.svg`, `.bmp`, `.ico`, and `.avif` with matching image content types.
- Relative image URLs resolve against the document's filesystem path and reject any path escaping the registered group root (404). `OpenImageAsync` decodes authored percent-escapes once after HTTP query binding.
