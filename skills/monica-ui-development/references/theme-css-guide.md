# Monica Theme CSS Guide

## Current Architecture

Monica splits theming cleanly between C# `MudTheme` definitions and per-theme CSS stylesheets.

### C# theme layer

- Definitions live under `src/UI/Monica.UI/Theming/Definitions/`, implement `IThemeDefinition`, expose `MonicaThemeKind Kind`, and register in `ThemeCatalog`.
- `ThemeState` (Scoped) owns the active kind, dark-mode flag, and token (`MonicaThemeKind.ToCssToken()`, e.g., `VibeUsageMatrix` → `vibe-usage-matrix`).
- `ModuleUIOption.DefaultTheme` and `DefaultDarkMode` supply first-visit defaults; persisted browser preferences (`IBrowserStorage` key `theme:data`, stored in `localStorage` as `mo:theme:data`) win afterward.
- `ThemeProviderHost` applies both `class="mo-theme-{theme-token}-{mode}"` and `data-theme="{theme-token}-{mode}"`.

### CSS theme layer

- Per-theme stylesheets live under `src/UI/Monica.UI/wwwroot/css/themes/` and are imported by `src/UI/Monica.UI/wwwroot/css/mo-theme-main.css`.
- Keep color palettes, typography defaults, shadows, and MudBlazor layout tokens in C# `MudTheme`; use theme CSS for custom surfaces, borders, radii, shared component structures, and light/dark treatments.

### Markdown and code highlighting

`ThemeProviderHost` renders `MudThemeProvider` using the active `MudTheme` with native `PaletteLight` and `PaletteDark`. The Markdown renderer styles semantic code tokens through `wwwroot/css/markdown/mo-markdown-code.css`:

- `--mo-code-text`, `--mo-code-background`
- `--mo-code-keyword`, `--mo-code-type`, `--mo-code-function`, `--mo-code-number`, `--mo-code-string`, `--mo-code-comment`, `--mo-code-meta`

Custom themes inherit light/dark defaults derived from the Mud palette. Built-in themes assign explicit syntax palettes on both `:root[data-theme="<token>-<mode>"]` and `.mo-theme-<token>-<mode>`, so portaled dialogs match the active theme as well. Keep syntax colors in this CSS token contract and shared prose structure in `mo-markdown-default.css`, imported by `mo-theme-main.css`. Verify code blocks after switching theme and color mode, including newly rendered content.

### Shared typography roles

`src/UI/Monica.UI/wwwroot/css/mo-fonts.css` defines shared local WOFF2 faces and public font roles: `--mo-font-family-body` resolves from `--mud-typography-default-family`, `--mo-font-family-display` from `--mud-typography-h1-family`, and `--mo-font-family-mono` owns diagnostic/code text. Never duplicate a theme's font list in feature CSS or add per-theme public-role overrides.

Shared faces keep stable CSS aliases (`MoGroveSerifSC` / `Noto Serif SC` share one variable CJK asset; `MoM3Text` / `MoM3Display` share one Roboto asset) with weight ranges matching actual variation axes. See [offline font requirements](offline-requirements.md) for coverage, provenance, and licensing. During theme switching, inspect the realized font on the element painting visible glyphs (both Latin and CJK, cold and warm loads) rather than trusting ancestor computed families alone.

### Shared scrollbars

`ThemeProviderHost` sets `MudThemeProvider.DefaultScrollbar="true"` to disable MudBlazor's injected grey `html, body *` scrollbar rule. `components/mo-scrollbar.css` (imported by `mo-theme-main.css`) owns viewport, drawer, overlay, and nested panel scrollbars (including MudBlazor textarea selectors).

- Define `--mo-color-scrollbar-thumb`, `--mo-color-scrollbar-thumb-hover`, `--mo-color-scrollbar-thumb-active`, and `--mo-scrollbar-radius` on both `:root[data-theme="..."]` and `.mo-theme-...` from active Mud palette roles so portals update on theme/mode switches.
- Tracks stay transparent (8px target / 4px core on fine pointers; 12px target on coarse pointers; native scrollbars in forced-colors mode).
- Keep overflow, overscroll, and stable gutters on component owners. Remove local scrollbar colors and `scrollbar-width: thin` overrides (preserve deliberate `scrollbar-width: none` on hidden navigation rails). Non-auto `scrollbar-width`/`scrollbar-color` suppresses Chromium WebKit pseudo-element styling; the shared renderer resets them in its WebKit branch.

## Theme Authoring Workflow

1. Add a `MonicaThemeKind` enum value and an `IThemeDefinition` under `src/UI/Monica.UI/Theming/Definitions/` returning `Kind`.
2. Register the definition in `ThemeCatalog` and add `Theme:Options:{EnumValue}:Name` and `:Description` localization entries.
3. Define native light/dark palettes, and override the Markdown syntax tokens for the new theme only when the adaptive defaults are insufficient.
4. Create `src/UI/Monica.UI/wwwroot/css/themes/mo-theme-{theme-token}.css` (ordered by tokens → shell → navigation → surfaces → forms → tables → overlays) and import it from `mo-theme-main.css`.
5. Verify theme switching through native Appearance controls (awaiting control `aria-pressed="true"`, settled palette, layout, and transitions) in both modes across multiple pages.

## CSS Structure Rules

### 1. Define tokens on both wrapper class and `data-theme` root

```css
:root[data-theme="example-light"],
.mo-theme-example-light {
    --mo-example-panel: rgba(255, 255, 255, 0.92);
}
```

Defining tokens on `:root[data-theme="..."]` ensures portaled dialogs, popovers, tooltips, and scrollbars outside `.mo-theme-*` receive the active theme.

### 2. Keep palette ownership in C#

- **Palette vs text utilities:** `Color.Secondary` selects the Secondary accent, and native `mud-*-text` utilities carry `!important` that overrides muted isolated CSS. Use text-role tokens for prose, timestamps, and captions; remove unnecessary accent parameters instead of overriding them.
- **Enabled icons (`ActionDefault`):** `ActionDefault` owns enabled native icon paint (menus, icon buttons) and must reach >= 3:1 contrast against actual surfaces at rest, hover, and focus while preserving `ActionDisabled`. Fix shared failures in the C# palette definition rather than scattering page overrides.
- **Contrast pairs:** Pair every solid accent with its matching contrast-text role (`PrimaryContrastText`, etc.) and verify >= 4.5:1 small-text contrast in both modes—including inverted selected states and translucent hover fills.

### 3. Isolate theme previews from application wrapper styles

Never apply `.mo-theme-*` wrapper classes to Appearance preview cards or icons—those wrappers can own viewport-level pseudo-element decorations and broad descendant rules. Scope previews via `data-theme` tokens and `MonicaIcon`'s `ThemeKind`/`IsDarkMode` parameters.

### 4. Prefer shared MudBlazor selectors and clean specificity

Target stable MudBlazor structures (`.mud-card`, `.mud-dialog`, `.mud-data-grid`, `.mud-tabs`, `.mud-input-outlined`) rather than page-only hooks.

- **Dialog title Close action:** Native dialog title actions render outside feature isolated wrappers; style them via shared theme selectors anchored to the title/dialog (never relying on an animation transform that vanishes under `prefers-reduced-motion`).
- **Focused floating field captions:** MudBlazor v9 colors focused captions with raw `Primary`. `themes/mo-theme-components.css` keeps enabled non-error focused captions on `TextPrimary` using `:where()` for theme/exclusion clauses (matching native specificity without `!important`), preserving disabled, error, and inverse-band roles.
- **Keep button geometry overridable:** Never force pill radii, padding, or min-height onto global `.mud-button` rules with `!important`—Appearance cards and Topbar overflow measurement depend on component-owned geometry. Pair button fills with contrast-text roles and verify across every theme (including dark expressive themes that override button text color).

## High-Risk Component Areas

### Drawer positioning belongs to its layout owner

Modal evidence inspectors use the [shared `MoSideSheet` contract](../../monica-ui-components/references/visual-components.md#modal-evidence-side-sheets) (backed by `MudDialog` and global `mo-side-sheet` CSS); never rebuild them with a page-local `MudDrawer`.

For remaining native drawers (shell navigation and deliberately bounded panels):

- Never apply `position: relative` to `.mud-drawer` or to elevated `.mud-paper` rules without excluding `.mud-drawer`—doing so pulls closed temporary drawers into the shell grid and collapses content height.
- MudBlazor v9 treats a drawer as fixed only inside a cascading `MudLayout`. Full-viewport drawers outside `MudLayout` use `Class="mo-viewport-drawer"` (owned by `layout/mo-page-shell.css`); never remove the shell scroll owner's `position: relative` as a workaround.

### Hidden measurement elements and absolute page content

- **Navigation measurement rails:** Keep hidden overflow-measurement rails offscreen both horizontally and vertically; `visibility: hidden` + vertical offset alone still expands document horizontal scroll width.

### Absolute page content belongs to the page scroll owner

`.mo-body-content` establishes both the positioned containing block and page scroll host so absolutely positioned descendants (including 1px screen-reader labels) never expand `document`/`body` scroll dimensions. Keep that positioning on the shared scroll owner while native portals remain outside it.

### Tabs, grids, flush tables, and portaled options

- **`MudTabs` scrolling (`GetAllTabsSize`):** MudBlazor v9 sums tab bounding boxes without margins or flex gaps—never add inline margins/gaps between horizontal tabs (or block margins/gaps between vertical tabs), or scroll arrows disable while the last tab remains clipped. Use internal tab padding instead. For `ApplyEffectsToContainer="true"` and `MudDataGrid` hover-hidden headers, see [theme pitfalls](theme-authoring-pitfalls.md).
- **Flush tables inside rounded cards:** Set `Square="true" Elevation="0"` on `MudTable` / `MudDataGrid`. `components/mo-table.css` zeros radius on `.mud-table-square` and its direct `.mud-table-container` so the outer card owns rounded clipping cleanly.
- **Resolved contrast on actual glyph owners:** Palette preflight alone cannot catch theme cascade overrides or translucent ancestors—measure the actual element painting visible glyphs against its composed background in rest, hover, focus, and selected states.
- **Portaled option labels:** Wrap feature-owned option text inside a native `<span class="owned-option-label">` so scoped selectors such as `.mud-selected-item:not(.mud-list-item-disabled) .owned-option-label` style portaled options without global overrides.
- **Snackbars and overlays:** Whenever replacing container backgrounds, verify text, action button, icon, and all severity variants together.

## Layout Hooks (`mo-theme-main.css`)

Layout hooks are lightweight classes passed through parameters like `PopoverClass` or `ListClass` to express shared sizing, positioning, or scroll rules that MudBlazor parameters cannot express. They live only in `mo-theme-main.css`, use the `mo-{area}-{purpose}` prefix, and never define colors, borders, or shadows.

| Class | Purpose | Used by |
| --- | --- | --- |
| `mo-nav-menu-popover` | 240px min-width for category menus | `NavBarDropdown` |
| `mo-nav-menu-popover-more` | 220px min-width for overflow menu | `NavBarMore` |
| `mo-nav-menu-popover-compact` | Fixed width in compact/mobile mode | `NavBarMore` (compact) |
| `mo-nav-menu-popover-scrollable` | Viewport-offset max-height + scroll | `NavBarMore`, `NavBarDropdown` submenus |
| `mo-nav-menu-popover-submenu` | Nested submenu max-height variant | `NavBarMore` submenus |
| `mo-nav-menu-list` | `white-space: nowrap` for menu items | All NavBar menus |

## Related References

- [Theme authoring pitfalls](theme-authoring-pitfalls.md)
- [Browser storage guide](browser-storage-guide.md)
