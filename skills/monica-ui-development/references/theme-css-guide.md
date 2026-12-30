# Console theme CSS

## Document ownership

`layout/mo-reset.css` scopes its baseline to `<html data-mo-surface="console">`. Use `:where()` to keep headings, native controls, focus, disabled and hidden states easy to override. Native fields inherit typography. Product supplies its own baseline.

Render `<ThemeStartup />` in the static Console head before the first stylesheet. Load `themes/mo-palette.css` before `mo-theme-main.css` through separate `@Assets` links under `_content/Monica.UI.Console/css/` so each gets its own fingerprint. The script receives host defaults and the numeric theme allowlist from the server, then sets `data-theme` and the corresponding class on `<html>` before paint. For example, `data-theme="grove-dark"` and `mo-theme-grove-dark` describe the same resolved selection. The body and overlays inherit their values from the document root.

Inside the interactive root, use one `ThemeProviderHost`. Its circuit-scoped `IThemeState` exposes the selected `Preference` and resolved `IsDarkMode`. Select both values together with `SetTheme(MonicaThemeKind.Grove, null)` to follow system changes. Use explicit `true` for dark and `false` for light. Keep theme and navigation layout drafts private until Apply. See [preference storage](browser-storage-guide.md#theme-persistence-pattern).

Popover and dialog primitives own position and dismissal. Use `--mo-duration-fast` for interaction feedback, `--mo-duration-enter` for reveals and `--mo-ease` for both. Fade measured popovers in place. Transforms change their measured bounds. Disable transitions in reduced motion so popup coordinates take effect on the first frame.

## Shell layout

Only documents using the shell have this geometry. `MainLayout.razor.css` and `NavBar.razor.css` own it across themes. Keep layout and color preferences independent. See `$monica-infra-ui` → `references/shell-and-access.md` for authorization, identity, destination matching and focus mode.

| Layout | Preserve |
| --- | --- |
| Sidebar | A 64px category rail and a 232px context panel share one frame. Collapsing leaves the rail. A category button then opens a temporary 248px panel without resizing the page. |
| Topbar | One 56px row for brand, root categories, width-aware overflow and configured actions. Expand deeper groups inside the category popup. |
| Both | A 56px header and inset content sheet with `--mo-radius-panel` corners. The main scroll region is the `page` inline-size container. At 929px and below the sheet becomes edge-to-edge and navigation uses a temporary modal drawer. |

Keep the adaptive Monica mark in the shell and preview. Retain configured actions and authorized counts. Preserve native links, navigation labels and the active page during layout changes. Check the rail in short viewports, focus after dismissal, overflow and nested groups. Compare widths around the breakpoint, a phone and a desktop. Verify [Apply, Cancel and reload](theme-authoring-pitfalls.md#first-paint-and-persistence).

## Shared card surfaces

Use `mo-card-surface` for an independent card or grouped evidence surface. Rows, dialogs, overlays, charts and structural panels keep their own interactions. Keep informational cards still with a subtle border or shadow response.

Set `data-mo-card-tone` to `neutral`, `primary`, `secondary`, `info`, `success`, `warning` or `error` to resolve `--mo-card-accent`. For a compact group where a rail aids scanning, add `<span class="mo-card-surface__rail" aria-hidden="true"></span>` as a direct child. This leaves pseudo-elements available to themes. The rail defaults to 3px with a 12px block inset. Themes can adjust `--mo-card-rail-*` and `--mo-card-hover-*`. Use one primary cue per group.

## Color roles

The native source is `src/UI/Monica.UI.Console/wwwroot/css/themes/mo-palette.css`. Shared component roles derive from it in `mo-theme-main.css` and the theme stylesheets. Feature CSS consumes those roles. Local spacing, layout and geometry belong in the component's isolated stylesheet.

| Purpose | Roles |
| --- | --- |
| Canvas, panel, quiet region | `--mo-color-background`, `--mo-color-surface`, `--mo-color-surface-muted` |
| Modal, floating menu or notification, modal backdrop | `--mo-color-surface-raised`, `--mo-color-surface-floating`, `--mo-color-overlay` |
| Body, supporting copy, disabled text | `--mo-color-text`, `--mo-color-text-muted`, `--mo-color-text-disabled` |
| Boundaries | `--mo-color-divider`, `--mo-color-border` and `--mo-field-stroke` for native field edges |
| Action fill and label | `--mo-color-accent-solid` and `--mo-color-on-accent-solid` |
| Tinted status | `--mo-color-state-info-soft-background`, `--mo-color-state-info-soft-text`, `--mo-color-state-info-soft-border` |
| Chart and illustration | `--mo-color-accent`, `--mo-color-secondary`, `--mo-color-role-third` and state colors |
| Geometry and elevation | `--mo-radius-control`, `--mo-radius-tile`, `--mo-radius-panel` and `--mo-shadow-rest` |

Solid pairs exist for `accent`, `secondary`, `info`, `success`, `warning` and `error`. Use the solid foreground on a quiet surface or pair it with its matching on-color for a filled control. Selection, severity and disabled state carry different meanings. Keep a readable text or icon cue beside color. Verify actual foreground contrast after hover, press and focus treatments.

The `-rgb` roles contain three comma-separated channels. Use `rgba(var(--mo-color-accent-rgb), .12)` for an explicit alpha. Use `color-mix(in srgb, var(--mo-color-accent) 10%, var(--mo-color-surface))` for an opaque tint. Never append an alpha to a complete color token.

## Add or adjust a theme

1. Give a new `MonicaThemeKind` a unique stable number. Keep `Default = 0` and `Classic = 1`. Classic keeps the Material indigo and pink identity. Add localized `Theme:Options:{Kind}:Name` and `Description` values for each supported culture.
2. In `mo-palette.css` define one family block for fonts, sizing and geometry and one block per resolved color mode. Use the existing selectors for the document, brand icon and local palette preview. The common block recomputes derived roles in each scope. Keep the third category distinct from primary, secondary and info colors. Recompute aliases wherever their inputs change, including previews.
3. Add a dedicated `themes/mo-theme-{token}.css` only for theme-specific treatments. Import it through `mo-theme-main.css`. Components own overlays, viewport geometry and shared interactions. Supply shape, ink and timing through roles. For optional sidebar art, keep the mask consumer alongside the theme files so relative URLs resolve from the same static asset directory.
4. Render a preview with `data-mo-palette-preview` and `data-theme="@kind.ToDataAttribute(dark)"`. Pass `ThemeKind` and `IsDarkMode` to `MonicaIcon` for a standalone preview. Keep application theme classes off preview descendants. When staging system mode, use `prefers-color-scheme` for the samples and icon. A document in fixed mode has no live system listener.
5. Run the [palette and resource checks](repository-tooling.md) and inspect [browser behavior](theme-authoring-pitfalls.md). Compare [Precision](monica-precision-design-language.md) and [Grove](monica-grove-design-language.md) as distinct type and layout examples.

## Markdown and code highlighting

The optional Content assets own syntax highlighting and prose styles. Use `--mo-code-text`, `--mo-code-background` and the keyword, type, function, number, string, comment and meta roles. Keep Markdown `StyleKey` independent of document color mode. Check existing and newly inserted blocks after a switch. Canvas and SVG renderers that require concrete colors read the computed roles on the owning element and refresh cached paint after the document changes.

## Shared typography roles

`mo-fonts.css` declares local WOFF2 faces and offline fallback stacks. Use `--mo-font-family-body` for interface text, `--mo-font-family-display` for display type and `--mo-font-family-mono` for diagnostics. Check the font used by actual Latin and CJK glyphs on a cold load. See [font provenance and coverage](offline-requirements.md).

## Shared scrollbars

`components/mo-scrollbar.css` owns viewport and nested scrollbars. A theme sets `--mo-color-scrollbar-thumb`, its `-hover` and `-active` variants and `--mo-scrollbar-radius`. Keep overflow, stable gutters and overscroll behavior on the scroll owner. Preserve transparent tracks and the forced-colors fallback. A local `scrollbar-width` or `scrollbar-color` rule can override WebKit thumb styling.
