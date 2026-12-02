# Monica working-interface design language

Use this reference when designing, implementing, or reviewing an operational Monica page. It owns task analysis, evidence honesty, density, responsive containment, interaction state, and acceptance. The shared [visual language](monica-visual-language.md) owns the signature region, color role map, scale tiers, and component vocabulary; where the two overlap on visual treatment, the visual language wins. Theme identity belongs to [Precision Default](monica-precision-design-language.md) and [Grove](monica-grove-design-language.md).

## Start from the operator's task

Inspect the real page, its state owner, registered actions, facade data, authorization, and representative runtime values before choosing a composition. Write one sentence explaining what the operator must understand or do, then structure hierarchy around the first decision, its supporting evidence, and the next action rather than around property count.

| Task | Starting composition |
| --- | --- |
| Readiness and diagnostics | Current decision, affected evidence, then inspectable registry |
| Configuration and editing | Searchable definition catalog + one continuous inset editor, validation, then save/apply state |
| Discovery and exploration | Search or category selection, comparable results, then contextual details |
| Execution and logs | Scope and time selection, ordered records, then selected-event evidence |
| Reading and documentation | Navigation and readable content measure with proportional actions |

- Treat these as starting points, not mandatory widgets. Never add an attention panel without an actionable attention state or a headline statistic where the task is editing.
- For configuration editing, keep section navigation inside the editing task so it leads to the target field group instead of creating a third narrow scroll pane.

## Present honest decisions and evidence

- **Separate summary scope from filtered results:** A host-wide status or total registration count must not silently change meaning when the visible registry is filtered. Label scopes whenever they differ and link concerning summaries to their responsible records.
- **Keep empty and failure states distinct:** Differentiate missing coverage, loading, stale data, query failure, access denial, zero records, and zero filter matches. Zero records never prove health, and a live snapshot never establishes history or trend. Never fabricate metrics, comparison periods, or unsupported charts; keep facade evidence HTML-encoded as text.
- **Separate draft edits from authoritative validation:** Portable field/fragment checks can pass while complete-group save constraints fail. Keep editing, staged drafts, and authoritative complete-group validation visibly distinct.
- **Count charts and rankings:** Use a zero-based numerical axis with unit and interval/population; reduce tick density instead of shrinking SVG text on narrow screens. Expose inspectable interval data with exact inclusive/exclusive bounds and timezone offsets, mark partial intervals, and never connect discrete bucket counts to imply a rate. Ranking bars and percentages must share one stated denominator (including beyond Top N), keeping unavailable ratios distinct from measured zero.
- **Retained time series:** Space points by actual sample instants and keep exact observations keyboard/touch reachable (e.g., native sample browser rather than per-point SVG focus stops). Choose one numeric precision across the axis from its scale and measure endpoint/date labels inside the drawing lane. When retention shifts ordinals, reconcile selected observation, control value, and accessible text while preserving focus and explaining evicted fallbacks. Keep pointer preview separate from a frozen keyboard inspector.

## Make hierarchy through composition, type, and spacing

Give page identity clear prominence (category crumb when useful, title, task context, scope metadata, grouped actions, and last-update time) proportional to the task. Use the active theme's display, interface, and diagnostic font roles; keep monospace for identifiers, durations, code, and diagnostic values rather than prose. Disable browser `spellcheck` on the actual native `<input>` or `<textarea>` editing code, JSON, or identifiers (verify the forwarded native attribute, not an outer wrapper).

| Role | Starting treatment |
| --- | --- |
| Page identity | 28–36px, weight 500, deliberate line height |
| Section heading | 16–18px, weight 500 |
| Names and explanatory evidence | ~13px, weight 400 (selected names 500) |
| Secondary labels, timestamps, tags, counts | 10–11px only while comfortably readable |
| Major current decision | One larger statement when warranted |

Tune these starting values for the active theme, CJK readability, and viewport rather than treating them as global CSS overrides. Avoid shrinking descriptions into metadata or making every heading and row equally bold.

- **Captured code and diagnostic text:** Start near 13px monospace inside one inset reader surface whose page or dialog owns vertical scroll. Highlight proven tokens without breaking one selectable source stream (preserving blanks, punctuation, and unknown suffixes) or replacing raw text with parsed fragments; verify admitted copy payload and HTTP fallback focus.
- **Rhythm and insets:** Separate page gutters from surface insets (~24px section gaps, ~20–28px desktop / ~16–20px phone padding). Verify headings, controls, and empty states against their nearest painted surface—especially inside every dialog tab independently.
- **Surface-to-surface boundaries:** Inset independent child cards and notices from enclosing panels and local tab bars; use square internal boundaries for contiguous strips so the parent owns outer corners. Measure visible insets on all sides, including borders and shadows.

## Keep operational evidence concise

Use the [shared page time formatter](../../monica-ui-components/references/time-display.md) for timestamps and state the effective timezone once in the owning context view rather than repeating offsets or duplicate UTC strings per row. Default precision is seconds unless exact machine instants or plots require more.

For large identity collections, start with the real count and a few representative labels, exposing complete searchable identities on demand. A short display label never replaces the exact action or search identity. Place repeated explanations at their common owner, avoid repeating identical provenance labels, and keep low-frequency correlation IDs inspectable without expanding every row.

## Give surfaces distinct roles and character

Operational pages fill the full width provided by the shell without arbitrary root `max-width` caps (limit only local reading prose when line length requires it). Assign canvas, identity, ordinary evidence, contextual, raised-overlay, and semantic-state roles before styling so regions are visibly distinct rather than uniform neutral bordered boxes.

- **Grouping:** Put repeated facts in rows, lists, definition groups, contiguous statistic strips, or tables; reserve independent cards for independently actionable objects or genuinely distinct groups. Integrate filters directly with the results they scope.
- **Flush vs inset tables:** Declare the choice explicitly. Flush tables need padded cells, `Square="true"` on the inner native grid so nested radii never collide, and one outer owner that clips header, hover, selected-row, and pager paint while preserving focus rings and local horizontal scrolling. On stacked phone rows, apply horizontal inset directly on the stacked cells (preserving empty-row layout) and verify both `DataLabel` pseudo-labels and values.
- **Selection checkboxes and actions:** Native table checkbox negative margins can push glyphs flush to the surface; inspect label, icon-button, SVG, and focus bounds and keep compact targets from shrinking. Verify repeated Space toggles keep focus on the same input. For nullable mixed select-all checkboxes, derive mixed state from the checked subset, keep two-state user clicks, and sync the native DOM `indeterminate` property post-render (never add `aria-checked` or a third click cycle).
- **Elevation, gradients, and theme ownership:** Reserve pronounced depth for overlays. Follow the [gradient policy](monica-visual-language.md#gradient-policy) (single-hue tonal wash behind feature regions; solid controls, filters, rows, and dialogs). Keep geometry component-owned and never apply shared card-hover hooks to structural panels or nested facts. Consume only MudBlazor palette variables and approved `--mo-color-*` tokens; never hardcode a named theme palette into shared components. See [theme CSS](theme-css-guide.md) and [Precision Default](monica-precision-design-language.md).
- **Contrast and disabled states:** Scope active/hover/pressed action paint to enabled controls so native disabled appearance survives (including disabled links). Verify composited contrast in every theme and mode: 4.5:1 for normal text (including small metadata, severity captions, selected filters, and `TextSecondary` on tinted/hovered surfaces) and 3:1 for meaningful icons/dots/boundaries. Pair filled actions with their palette contrast-text role. For interactive fields on solid identity bands, supply contrasting foreground tokens on the local field subtree without recoloring the band or its portaled dropdown. Verify actual MudBlazor v9 selectors (e.g., `mud-chip-selected` on text-variant chips).

### Preserve semantic color in status filters

Map every domain status through its documented semantic palette role (`Success`, `Warning`, `Error`, `Info`, or neutral)—never repaint all selected statuses `Primary`. Use `Primary` or neutral for aggregate options like `All`, and never assign severity to an absence or zero count. Always pair color with text or a recognizable icon. Apply the exact same status mapping to row labels and badges, derived strictly from displayed status.

| State | Required treatment |
| --- | --- |
| Default | Visible semantic cue (dot, icon, text, or outline) with readable label and count |
| Selected | Stronger tonal fill, border, check, or pressed styling preserving each status's distinct semantic hue |
| Zero count | True zero with readable text (>= 4.5:1) and subdued semantic cue; keep operable if filtering remains useful |
| Focus / hover | Clear interaction feedback without overriding semantic hue or mimicking selection |

Verify default, selected, and zero-count states in both light and dark modes (4.5:1 text/counts, 3:1 icons/dots/borders). When a raw palette hue fails contrast, use a component-local `color-mix` toward `TextPrimary` that preserves semantic identity.

## Design responsive and scroll ownership explicitly

The shell owns the viewport and main scroll area; pages use available parent height instead of recalculating viewport heights from the AppBar.

- **Flex/grid shrinking and compact chrome:** Put `min-width: 0` (and `min-height: 0` when height-constrained) on shrinking flex/grid children. In compact headers, allow the brand wrapper and its version metadata to shrink (`flex-shrink: 0` defeats `min-width: 0`), truncating metadata locally with full-value inspection while keeping the action group inside the viewport.
- **MudBlazor breakpoints and CSS isolation:** Verify installed MudBlazor source before matching responsive CSS to `Breakpoint` (`v9.11.0`: `Xs` stacks at `<= 600px`, `Sm` at `<= 960px`). Use owner container queries (`@container`) when nested cards or forms adapt beside a sidebar or rail rather than relying only on viewport width. Account for `::before` role captions as real grid items. When styles fail to apply, inspect compiled `*.bundle.scp.css` and wrap with scoped `::deep` selectors; see [CSS isolation](css-isolation-fix-workflow.md) and [adaptive lists/tables](adaptive-mudblazor-list-table-pattern.md).
- **Scroll owners and tabs:** Give each intentional scroll region one owner and direction; never wrap a native scrollable table in a second scroller. Follow the [content-driven table scrolling contract](adaptive-mudblazor-list-table-pattern.md#scroll-only-when-the-content-requires-it). Check both `scrollWidth/clientWidth` and `scrollHeight/clientHeight` (an `overflow-x: auto` strip can grow an unintended vertical bar from a negative bottom margin). Keep `MudTabs` `MinimumTabWidth` within the narrowest scroll strip and verify inactive enabled tab contrast.
- **Observed-size drawer/pane modes and composers:** When parent size toggles persistent vs temporary modal drawers, observe the bounded workspace after render (excluding toolbars/gutters) and coordinate open/focus lifecycle, wide preferences, compact initial-open policy, and empty-outline hiding; guard reveals by document identity and navigation version (see [Markdown viewer](../../monica-ui-components/references/markdown.md#viewer-navigation-and-panes)). In fixed composers, keep staged attachments in one horizontal scroll strip (zero gap/bar when empty) and compact editor height on short parents.
- **Master/detail catalogs:** On wide owners, keep search/filters outside a content-sized, viewport-capped list scroller while the dossier flows in the shell (use sticky only when controls fit). Selection reveals the dossier heading below the app bar only if hidden, preserving list scroll; wide selection retains row focus while compact selection closes its disclosure and focuses the heading. Opening the compact disclosure reveals the selected/first visible entry (or search when empty) and supersedes pending focus; guard reveals by visit/selection/invocation (never refocus on refresh/filter). On intermediate widths, keep search full-width and pair compatible filters on one row. For Knowledge/RAG catalogs, keep search/filter catalog-local and selection in page state, close the disclosure before awaiting selection/focus, and never let filters redefine the selected base's full inventory.

## Preserve interaction and runtime state

- **Primitives and overlays:** Use native `<button>`/`<a>` for simple actions and disclosures; keep MudBlazor primitives for menus, popovers, dialogs, and drawers. Anchor contextual popovers inside the triggering control's positioned owner, size portaled popovers before their children so collision handling works, and expose tooltip explanations on keyboard focus as well as hover.
- **Modal drawers and focus traps:** Mount `MudFocusTrap` only while an overlay/temporary drawer is open; verify accessible dialog name on the native dialog, Escape/backdrop/route-change dismissal, and focus return. Before opening a nested confirmation from outside the trap or replacing a focused drill element, transfer or anchor focus to a connected native control inside the trap.
- **State ownership and request provenance:** Keep polling, cancellation, permissions, filters, and reconciliation in the existing state owner—never add a second polling loop or markup-only authorization; see [lifecycle guidance](blazor-best-practices.md) and [auto-refresh ownership](auto-refresh-page-pattern.md). Sync custom sort/toolbar indicators through native public templates or callbacks rather than duplicating state. Keep completed outputs tied to the request that produced them: editing drafts or failing a later attempt must not relabel prior output. Cancel and drain admitted invocations on retirement, guarding publication after cancellation even on structured `Result` envelopes, and never dispose borrowed circuit state.
- **Routes vs local tabs:** Give independent tools dedicated shell-registered routes (direct URLs, history, global search) linked via contextual navigation; reserve local tabs for subordinate views of one task.

### Keep contextual navigation consistent

Reuse `Monica.UI.Shared.Components.Navigation.MoWorkbenchNavigation` for peer operational routes: transparent wrapping rail, bottom divider, compact outlined icons, readable labels, and a `Primary` tonal active link (`aria-current="page"` only on the exact active route). Keep peer routes on one navigation level instead of stacking a route rail above a second full-width tab rail. Share consistent page-header typography, top padding, and header-to-rail baseline across sibling routes without fixed heights. When a subordinate local tab frame is justified, give its bar and body coherent opaque theme surfaces (`Surface` or opaque tonal mix, never a translucent hover token). Verify natural wrapping, contrast, focus outlines, and zero incidental scrollbars at intermediate and phone widths.

## Accept each page on real evidence

For staged redesigns, keep task notes and intentional decisions in `.ui-design/{feature}/` and raw session logs/browser reports in `.tmp/`. Capture real bridge states (populated, empty/filtered, detail, narrow) without masking failures.

- **Themes and viewports:** Verify Default and Grove (light/dark) plus an expressive theme (all themes when shared theme behavior changes), across Sidebar/Topbar, phone, intermediate, and breakpoint-boundary widths. In Appearance, await `aria-pressed="true"` before Apply, then await settled palette, `.mo-layout[data-layout]`, geometry, and transitions before capturing.
- **Local fidelity checks:** Check full shell-width use, every dialog tab's insets, flush table corners (including last row and pager), status filter contrast across normal/selected/zero states, enabled vs disabled contrast, and the [richness review](monica-visual-language.md#richness-review). Compare matched prototype states with computed metrics for repeated primitives—no-overflow never proves fidelity.
- **Embedded third-party interfaces:** Inspect the installed asset version and initializer; supply Monica palette/font roles from existing owners, keep examples distinct from executed responses, and reflow phone views so parameters, schemas, and final source lines stay reachable.
- **Rejection criteria:** Reject generic neutral panels with one accent, flattened hierarchy, invented data, misleading severity, unreadable text, incidental scrollbars, or lost keyboard access. Do not add UI rendering tests solely for visual redesigns.
