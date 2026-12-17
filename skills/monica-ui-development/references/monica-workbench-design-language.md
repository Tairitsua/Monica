# Console workbench layout and state

Use this guide for an operational Console page, including one opened without a shell. Product pages follow their own layout. For a new design use `$monica-ui-design` → `references/design-method.md`. The [visual language](monica-visual-language.md) owns composition, type scale and color.

## Start from the operator's task

Inspect the route, permissions, data source, state owner and available actions. Identify the first decision, what supports it and where the operator goes next. A catalog needs comparable records and contextual detail. An editor needs a continuous path from selection to validation and save. Keep section links inside that editing task. A diagnostic overview can lead with an actionable condition.

## Present honest decisions and evidence

- Label the population of each summary. Keep host totals stable when filtering only a list. Distinguish a failed read, denied access, missing coverage, no records and no matches. Render returned values as encoded text.
- Keep data, timestamp and accessible labels from the same snapshot. On refresh failure show its age and stop advancing snapshot-derived durations. A single observation cannot establish a trend.
- For counts start at zero. State the unit, window, inclusive or exclusive bounds and time zone. Mark partial buckets. Use the same denominator beyond Top N. Preserve the difference between unavailable and zero.
- Space observations at actual instants. Translate origins before comparing intervals and preserve overlapping work. Aggregate duration can exceed wall time. Use one precision per scale and reduce tick density to fit. Keep exact values accessible by keyboard and touch.
- When retention evicts a selection, preserve focus and reconcile the selected record, control value and accessible text. Explain any fallback. Keep pointer preview separate from a pinned inspection.

## Make hierarchy through composition, type, and spacing

Follow the [scale tiers](monica-visual-language.md#scale-tiers). Put common context in the header. Use a readable inset for captured text and preserve its exact selectable content, including punctuation and unknown suffixes. Check Copy and keyboard fallback. Disable spellcheck on the native code or identifier field.

Distinguish page gutters from panel padding. Start near 24px between sections and 20–28px inside desktop panels, 16–20px on phones. Check each tab's insets against its own painted surface.

## Keep operational evidence concise

State the effective [time zone](../../monica-ui-components/references/time-display.md) once per context. Show a useful count and sample for large collections. Keep the full identity available for inspection, searching, copying and actions. Stable record keys must distinguish names that render alike.

## Give surfaces distinct roles and character

Use the width available to working surfaces. Limit line length locally for prose. Separate independent cards with space and use straight internal boundaries for contiguous sections. Put filters next to their results. Follow [table edges](adaptive-list-table-pattern.md#own-the-table-edges) for cell padding, clipping and stacked labels.

Keep inline links identifiable before hover with an underline or `mo-vl-link`. Buttons and navigation items can use their own shape. Keep focus visible. Only enabled actions receive interactive paint.

### Preserve semantic color in status filters

Derive status from the displayed state. Keep each hue consistent in counts, rows, badges and selected chips. Use a neutral or accent role for “All”. A zero count remains readable and can still be selectable. Pair color with text or an icon. Indicate selection independently with a check, fill, border or pressed state. Test hover, keyboard focus and zero counts against the [painted background](theme-authoring-pitfalls.md#text-and-interaction-contrast).

## Design responsive and scroll ownership explicitly

Use the available parent height. The [shell](theme-css-guide.md#shell-layout) owns the viewport and main scroll region when present. Measure the relevant container and allow flex and grid children to shrink with `min-width: 0` and, where bounded, `min-height: 0`. Preserve visible actions when header metadata truncates.

| Area | Behavior to preserve |
| --- | --- |
| List or table | [One owner per scroll axis](adaptive-list-table-pattern.md#scroll-only-when-the-content-requires-it). Check both scroll dimensions, localized labels and the last action. |
| Master and detail | On wide layouts keep search above the bounded list, retain row focus and reveal a hidden detail heading without losing list position. On compact layouts close the disclosure before awaiting selection and focus the detail heading. Reopening reveals the selection or first result, or search when empty. |
| Refresh or change of selection | Keep focus requests tied to the current visit, selection and invocation. Refresh and filter changes must not steal focus. A local catalog filter leaves the selected object's full inventory intact. |
| Drawer or composer | Measure the bounded workspace after render. Preserve wide preferences separately from compact initial state. Follow [viewer panes](../../monica-ui-components/references/markdown.md#viewer-navigation-and-panes). Collapse an empty attachment strip and keep the editor usable on short screens. |

## Preserve interaction and runtime state

Use [controls and overlays](../../monica-ui-components/references/visual-components.md) with stable triggers. Keep the active tab visible while polling. Verify popup positioning after resize or scroll and expose hover information on keyboard focus. Follow [component lifetime](blazor-best-practices.md) and [polling](auto-refresh-page-pattern.md). Tie results to the request and target that produced them. Distinguish local validation, staged changes and server acceptance.

### Keep contextual navigation consistent

Give peer tools deep links and `MoWorkbenchNavigation` with `aria-current="page"` on the active destination. Use tabs only for subordinate views. Align sibling headers and let rails wrap at natural heights. Keep the local tab bar and panel opaque. Verify navigation with and without the shell where supported.

## Accept each page on real evidence

Compare populated, filtered, empty, detail and failure states relevant to the change. Verify keyboard paths, actual focus, contrast, owner dimensions and screenshots. Inspect the first and last rows, each dialog tab, zero counts and disabled controls. For an embedded interface verify the installed initializer, real responses and reachability of the last line.

For a Console redesign cover Default and Grove in both modes plus an expressive theme. Check phone, intermediate and breakpoint widths. When using Shell, include Sidebar and Topbar. For shared theme or control changes cover every affected theme and mode. In Appearance wait for the staged option's `aria-pressed="true"` before Apply, then let the palette, layout and transitions settle. Follow [prototype acceptance](prototype-replication.md#verify-appearance-and-behavior-separately) when matching an approved design.
