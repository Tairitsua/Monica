# Render and publish Markdown documents

Reference `Monica.UI.Content` to render strings or diagrams in a Blazor document. The package contains Markdig, code highlighting, copy controls and an offline Mermaid runtime. The component namespace is `Monica.UI.Shared.Components.Markdown`. It requires no Monica module, shell, icon catalog or service registration.

## Include the content assets

A standalone .NET 10 Blazor document with `MapStaticAssets()` can resolve the following stylesheet paths through its asset collection. If the application already loads the library's isolated styles via its generated `.styles.css`, omit the second link.

```razor
<link rel="stylesheet" href="@Assets["_content/Monica.UI.Content/css/mo-content.css"]" />
<link rel="stylesheet" href="@Assets["_content/Monica.UI.Content/Monica.UI.Content.bundle.scp.css"]" />
```

On a Monica host, register both paths from `MoContentAssets.StyleSheets` with `ModuleUIHostOption.AddStyleSheet` on each consuming surface. AI chat, Markdown and Swagger already do this for Console. Product opts in separately. Each document deduplicates its stylesheets. See `$monica-infra-ui` → `references/application-hosting.md`.

Prose, links and code render during SSR. Enable interactivity for callbacks, copy commands and diagrams. The browser loads copy support on first use and diagram assets only for enabled Mermaid content. Blocked clipboard writes show a localized error and leave the text selectable.

Controls use the request's UI culture, with English and Simplified Chinese resources in the package. Content inherits the surrounding semantic palette with scoped light defaults and dark defaults under `:root[data-theme$="-dark"]`. Diagrams refresh after a document palette change.

## Register document libraries and Markdown UI

Grant `Markdown.View` to read, search and refresh the catalog through the scoped `MarkdownFacade` or browse it at `/markdown`. Local document assets require the same permission. Publish only content suitable for that audience. Rendering a supplied string does not authorize a catalog read.

- `Monica.Markdown` provides `AddMarkdown()` for the searchable catalog and `MarkdownFacade`. Register each root with `AddDocumentGroup(key, title, basePath)`. If your application uses `Monica.EventBus`, reference it directly.
- For custom storage, implement `IMarkdownDocumentProvider` and call `AddMarkdown().UseDocumentProvider<TProvider>()`. To expand tokens while retaining disk scanning and change notifications, delegate those operations to `FileSystemMarkdownDocumentProvider` and transform the content returned by `GetDocumentContentAsync`.
- `Monica.Markdown.UI` provides `AddMarkdownUI()` for `/markdown` and local images. The web host calls `app.UseMonica()` and `app.MapMonica()`.

```csharp
builder.AddMonica(monica =>
{
    monica.AddMarkdown()
        .AddDocumentGroup("handbook", "Handbook", "docs/handbook")
        .EnableMultilingualDocuments();
    monica.AddMarkdownUI();
});
```

- The catalog discovers `.md`/`.markdown`, parses front matter, and excludes common build/tool folders (`AddExcludedFolders` extends; `WithExcludedFolders` replaces). `EnableMultilingualDocuments()` maps top-level supported culture folders (`en-US`, `zh-CN`) as language roots.
- Programmatic callers use `MarkdownFacade` (`GetAllDocumentGroupsAsync`, `GetDocumentTreeAsync`, `GetDocumentContentAsync`, `SearchDocumentsAsync`, `RefreshGroupAsync`, `RefreshAllAsync`), checking `Result` before reading `Data`. The document tree is a `MarkdownDocumentNode`. Read each entry through `Data` and traverse `Children` in navigation order. Custom scanners construct the root with `new MarkdownDocumentNode(data)` and call `AddChild(childData)` on the parent. Search defaults to fuzzy matching, min length `2`, max `50` results, and `180` preview characters.
- `group.FindBySourcePath("en-US/guide.md")` returns the scan's first case-insensitive source match. Get the current group after refreshing. For viewer paths, use `group.FindDocument("guide.md", "en-US")`.

## Embed Markdown and inspect diagrams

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
- Use [named diagram views](mermaid-views.md) for synchronized diagrams and explanations. `MoMarkdownProps.Heading.OverrideTypo` maps a `MoMarkdownTypography` role to another role without changing the HTML heading level. `Body.OverrideTypo` accepts the same enum. `MoMarkdownStyling.Link.Underline` defaults to `MoMarkdownUnderline.Always` so readers can identify inline links before hovering. `Hover` includes keyboard focus. Use `Hover` or `None` only when links have another visible cue.
- Register an optional `IMoMarkdownAssetResolver` to translate document-local links and images. The link override runs first, followed by the asset resolver, then the renderer's URL check. A null result from either override suppresses the destination. Without a resolver, the renderer validates the URL directly. A custom `MoMarkdownRenderer` host can compose the same policy through `MoMarkdownProps.ForDocument`.
- `FencedCodeCopyLabel` shows the language and localized copy command above ordinary fences. Otherwise `Styling.CodeBlock.CopyButton` (default true) controls copying. Common source/configuration languages are highlighted; unknown languages stay plain text.
- Set `--mo-markdown-inline-code-foreground` to customize inline code color (default: readable theme accent).
- `DisableHtml` defaults to `true`. Raw HTML appears as text. Resolved Markdown links and images accept relative references and HTTP(S) URLs. Other destinations keep only their labels or alt text. Set `DisableHtml="false"` only for host-controlled documents, as the `/markdown` catalog does. This permits unsanitized HTML and links such as `mailto:`.
- `LinkTemplate` receives the authored URL and formatted label before resolution. Validate destinations in the template or return null for ordinary rendering. `OnLinkClick` receives the permitted, resolved URL. Otherwise HTTP(S) links open in a new tab unless `Props.Link.DisableTargetBlank` is true.
- `HeadingsChanged` includes authored anchor aliases. Custom pipelines should omit automatic identifiers to retain that distinction.

### Open application details from flowchart nodes

Pass `MermaidNodes` (`IReadOnlyDictionary<string, MoMermaidNode>`) and `MermaidNodeActivated` (`EventCallback<string>`) to turn bound ASCII flowchart aliases (`[A-Za-z][A-Za-z0-9_]*`) into keyboard-accessible buttons with optional icons and kind tooltips. Resolve the returned alias against your binding map (not the visible label), and keep an adjacent accessible list. Mermaid always runs with `securityLevel: strict`; do not author raw `click` callbacks in Markdown.

## Viewer navigation and panes

`/markdown` uses `MarkdownViewerLocation(group, document, fragment, culture).ToRelativeUri()` for shareable URLs. Relative `.md` links rewrite automatically. Pass a logical path without a culture prefix and specify the language separately. The language selector changes the article independently of shell labels.

```csharp
using Monica.Markdown.UI.Models;

var href = new MarkdownViewerLocation(
    "handbook", "getting-started.md", "installation", "en-US").ToRelativeUri();
```

- Use the URI as a base-relative href or pass it directly to `NavigationManager.NavigateTo`. Resolve an absolute URL against the application base URI. The route template keeps its leading slash for registration. Viewer links, heading links and generated local image URLs retain a mounted base path such as `/lab/`.
- The bare route opens the first scanner-ordered document in the first library without a blocking fault. Use `view=atlas` for the library inventory, folders, recent documents, and translation parity across detected languages.
- The URL stores the tree filter in `q`, the section in the fragment (including authored {#id} anchors), and the selected search match in `hit`. Changing document language keeps the logical path and offers translations that exist.
- Open search with `Ctrl+K`, `Cmd+K` or `/`. Typing invalidates results immediately and waits `ModuleMarkdownUIOption.DocumentSearchDebounceMilliseconds` (250 by default). Scope changes search immediately. Arrow keys move locally. Enter opens the focused or first result. Escape restores focus.
- When opening the search or library dialog yourself, await [session retirement](visual-components.md#console-dialogs-and-announcements) before applying a selection.
- Rescan failure retains the last accepted catalog. The snapshot time records the last successful catalog read in the current visit.
- A tree read failure keeps articles available from the accepted catalog and puts Retry in the library rail. Path and language-layout faults show the affected paths and offer path copying and a rescan.
- The article scrolls in the Shell content area or, without Shell, the document. With at least 560px of available height, the library pins at 760px of workspace width and the outline at 1020px when headings exist. Smaller workspaces use temporary drawers.
- When embedding viewer subcomponents directly, keep pane visibility and load/error state page-owned: wire sidebar/search/language/outline toggles on `DocumentViewerToolbar`, pass the full catalog `Document` to `DocumentMetadataPanel` (which renders non-reserved front-matter fields as chips), and keep one visible `DocumentLibrarySwitcher` per composition.

## Local image assets

`AddMarkdownUI()` serves local images at `/markdown-ui/assets/{groupKey}` by default. Set `EnableLocalImageAssetEndpoint = false` to disable serving or `AssetEndpointBasePath` to change the base path. The endpoint requires `Markdown.View`.

- Mapped at `/markdown-ui/assets/{groupKey}` (configurable via `AssetEndpointBasePath`), allowing `.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.svg`, `.bmp`, `.ico`, and `.avif` with matching image content types.
- Relative image URLs resolve against the document's filesystem path and reject any path escaping the registered group root (404). `OpenImageAsync` decodes authored percent-escapes once after HTTP query binding.
