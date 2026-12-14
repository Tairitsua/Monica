# Theme Authoring Pitfalls and Verification Notes

Concrete regressions encountered while authoring Monica themes and the shared fixes that prevent them. For theme architecture, palette ownership, scrollbars, drawers, and layout hooks, see [theme CSS guide](theme-css-guide.md).

## 1. `MudTabs` stays transparent with `ApplyEffectsToContainer="true"`

When `ApplyEffectsToContainer="true"`, MudBlazor moves rounded, outlined, and elevation classes onto the root `.mud-tabs` element instead of `.mud-tabs-tabbar`. Styling only cards/papers leaves `.mud-tabs` and `.mud-tabs-panels` transparent.

- **Fix:** Style root `.mud-tabs` (`mud-tabs-rounded`, `mud-paper-outlined`, `mud-elevation-*`), direct `.mud-tabs-tabbar`, and `.mud-tabs-panels` through shared theme selectors—never add page-only hooks like `dashboard-tabs`.

## 2. `MudDataGrid` header controls are hover-hidden by default

MudBlazor hides `.sort-direction-icon`, `.column-options-icon`, `.drag-icon-options`, and `.column-options .mud-menu .mud-icon-button-label` until hover, making headers look broken in themes expecting persistent affordances.

- **Fix:** Define a visible muted resting state and stronger hover/active state at the theme level after inspecting computed `opacity` and `color` on the button root, label container, and inner `<svg>` separately.
- **Verification:** Do not close a diagnosis-only note—verify live computed styles in both resting and interactive (hover/sorted/focus/open menu) states on any live bridge route rendering the same `MudDataGrid` header pattern.

## 3. Manual theme debugging requires the `mo:` storage prefix

`IBrowserStorage` automatically prefixes keys with `mo:`: application code reads `theme:data`, while DevTools/Playwright must write `mo:theme:data` using camelCase JSON with the `MonicaThemeKind` enum name (not the CSS token):

```json
{"themeKind":"VibeUsageMatrix","isDarkMode":true}
```

Use a fresh session or reload immediately after editing storage so a mounted page does not overwrite it from in-memory state.

## 4. Inspect DOM and computed styles across multiple routes and modes

Screenshots confirm appearance; they do not diagnose cascade errors. Inspect live DOM, computed styles, emitted selectors, and MudBlazor source when uncertain. Minimum check for any theme change: both light and dark modes, at least two routes reusing each affected MudBlazor component, and re-verification after removing temporary diagnostic hooks.

## 5. Auth-gated third-party theme references need a source-first fallback

When replicating a third-party site whose dashboard routes sit behind authentication or incomplete cookies, verify access explicitly and pivot immediately to public computed styles plus the reference repo's source tokens, typography, and shell components instead of blocking on live authenticated access.

## 6. Exact local WOFF2 fonts preserve theme metrics

Substituting a different monospace or display font shifts wrapping, density, and header rhythm. Vendor required fonts locally as WOFF2 under `src/UI/Monica.UI/wwwroot/fonts/` with local `@font-face` rules (never commit TTF/OTF runtime fonts or external CDN links; subset CJK fonts via `scripts/subset_ui_font.py --charset gb2312` and recheck with `--mode check --charset gb2312` after localization edits). Call out any unvendored fallback explicitly. See [offline requirements](offline-requirements.md).

## 7. Tooltip styling escapes `.mo-theme-*` wrappers

MudBlazor tooltips render inside overlays outside `.mo-theme-*` wrappers, so wrapper-only selectors leave mismatched contrast in light or dark mode.

- **Fix:** Target `:root[data-theme="..."] .mud-tooltip`, set explicit `color` alongside `background`, and set `.mud-tooltip-arrow::after` `border-top-color` explicitly (`border-color` shorthand loses to MudBlazor's `border-top-color: inherit`). Verify computed colors on live hover in both modes.

## 8. Broad theme surface selectors erase semantic colors

Assigning `background`, `border`, or `box-shadow` to broad `.mud-card` or `.mud-paper[class*="mud-elevation-"]` rules overwrites component-owned semantic cards (e.g., Job Scheduler health metrics) and breaks on hover.

- **Fix:** Mark component-painted `MudCard`/`MudPaper` instances with the style-less `mo-self-painted` class (`mo-theme-main.css`), and negate only `:not(.mo-self-painted)` (plus overlays) in broad theme surface selectors—never match component naming patterns like `state-*` or `metric-*`:

```css
.mo-theme-name-light :is(
    .mud-card:not(.mo-self-painted),
    .mud-paper[class*="mud-elevation-"]:not(.mo-self-painted):not(.mud-popover):not(.mud-tooltip):not(.mud-snackbar)
) {
    background: var(--theme-neutral-surface);
}
```

- **Chips:** Keep broad `.mud-chip` theme rules limited to typography, radius, and spacing so semantic filled chip colors survive; scope neutral chip overrides to their owning wrapper (e.g., `.cron-compact-wrapper`).
- Check segmented badges and compact tabs in both theme modes. Opaque segments cover inset shadows, so use an outer border and a single divider in the same color. Exclude `.mud-tabs.mo-self-painted` from broad surface rules and check `min-height` on `.mud-tabs-tabbar-inner` as well as `.mud-tab`.
- **Canary check:** Verify `/job-scheduler/definitions` chip colors and `/job-scheduler/definitions/{jobKey}` health cards in both light and dark modes.

## 9. Do not lump Mud popovers into generic panel selectors

Putting `.mud-popover`, `.mud-tooltip`, or `.mud-snackbar` into a shared card/panel selector that adds `position: relative` or width rules breaks overlay sizing and placement (tooltips stretch full-width; popovers clip or detach).

- **Fix:** Style `.mud-popover`, `.mud-menu`, `.mud-tooltip`, and `.mud-snackbar` in separate overlay selectors without layout-changing `position`/`inset`/width declarations. In particular, never override native `.mud-popover-fixed` with `position: absolute`—doing so subtracts document scroll twice and detaches menus after scrolling. Verify trigger/overlay bounds on real hover/click after scrolling.

## 10. Decorative textures and `overflow: hidden` break dense data surfaces

- **Textures:** Avoid repeating scanlines or stripe textures on shared cards/tables; reserve light accents for corner marks, borders, or glints and verify on dense pages (`module-system-dashboard`, `building-blocks`).
- **Clipping scroll hosts:** Never put `overflow: hidden` or interfering decorative pseudo-elements on `.mud-table-container`, `.mud-data-grid`, or other horizontal scroll hosts—it blocks wide-column scrolling and clips header overlays. Verify `scrollWidth > clientWidth` on wide tables.

## 13. A held ripple changes the rendered action background

A filled button that passes static contrast can still become illegible while pressed: MudBlazor mounts a descendant `.mud-ripple-effect` on pointer down at `--mud-ripple-opacity` until release, altering the composited fill beyond resting and hover computed styles.

- **Inspect:** Check the enabled button at rest, hover, keyboard focus, and native pointer-down hold (including descendants, pseudo-elements, opacity, and painted overlap after transitions settle). Compare the unchanged screenshot's solid interior against opaque label pixels (excluding antialiased edges) and report base computed colors separately from rendered composite pixels.
- **Fix:** Adjust state fill and ripple composition together—note that MudBlazor's filled-button rule sets `--mud-ripple-opacity` with `!important`, so verify the winning cascade declaration. Scope corrections to enabled actions while preserving native disabled guards. For mutating buttons, test pointer-down hold without submitting by moving outside before releasing and canceling the draft, then recheck post-release state and focus restoration.
