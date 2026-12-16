# Monica visual language

This reference owns the shared visual grammar of every Monica operational page: the signature region, color roles, scale tiers, surface layers, and reusable component vocabulary. It applies across all selectable themes. The [working-interface language](monica-workbench-design-language.md) owns task analysis, evidence honesty, responsive containment, and acceptance; [Precision Default](monica-precision-design-language.md), [Grove](monica-grove-design-language.md), and other theme definitions own concrete paint and fonts.

A page made of neutral bordered panels, small muted labels, and one accent fails this language even when contained and accessible. Every operational view should present a clear subject, meaningful multi-role color, deliberate scale contrast, and varied related surface shapes.

## Five principles

1. **One signature per page.** Build one feature region from real evidence that owns the first viewport (timeline, topology, distribution, ordered sequence, matrix, comparison, or decisive statement with supporting facts). A row of equal KPI boxes is not a signature.
2. **Multi-role color with consistent meaning.** Map the page's real categories to palette roles before styling and apply that exact map across the signature, meters, legends, nodes, and inspector.
3. **Scale contrast.** Use one display-scale value or statement per view, structural titles, readable evidence, and comfortable metadata ([scale tiers](#scale-tiers)). Create hierarchy via scale and weight contrast rather than bolding everything.
4. **Say the finding.** Place one data-backed finding sentence under the feature value with inline value marks and a link to the responsible record; omit it when data supports no conclusion.
5. **Layered surfaces.** Layer canvas, ordinary surface, tinted feature wash, soft semantic panels, and raised overlays. Use hairline dividers between rows; keep resting shadows nearly flat and reserve pronounced depth for overlays.

| Page task | Signature to consider |
| --- | --- |
| Startup, execution, timing | Lanes on a real time axis with scope brackets, threshold marker, and selectable spans |
| Schedules, recurring work | Per-definition lanes with retained history before capture instant, projected plan after, pruned history hatched |
| Topology, dependencies, routing | Graph or layered map with role-colored nodes and selected-context column |
| Inventory, registry | Distribution strip, ranked ledger with proportional meters, or two-category composition matrix |
| Health, readiness, diagnostics | Decisive state statement with contiguous fact grid and linked affected records |
| Configuration, editing | Selected-object identity band on a tonal wash above grouped fields (never an invented chart) |
| Logs, events, messages | Volume/severity strip over real interval, or per-state outcome lanes on stated peaks with retention marks |

When the facade exposes no quantitative data, make the signature structural (identity, grouping, composition)—never fabricate a chart.

## Color system

Use neutral plus at least two categorical palette roles whenever data has real categories. Map by category meaning, never by index or rainbow palette. Alternate solid and lighter mixes for adjacent segments within one category.

| Role | Console source | Use |
| --- | --- | --- |
| Identity or first category | `--mo-color-accent` | Signature emphasis, selection and primary category |
| Second category | `--mo-color-info` or `--mo-color-secondary` | Second contribution or meter segment |
| Third category | `--mo-color-role-third` | A genuine third category in the theme's role map |
| Host or baseline | `--mo-color-input-border`, `--mo-color-text-muted` | Context outside the measured subject |
| States | `--mo-color-success`, `--mo-color-warning`, `--mo-color-error` and the matching soft state roles | Actual status, warnings and exceeded budgets |

Use the role hue for a marker. Pair a filled control with the corresponding readable foreground. Keep small labels distinct from swatches.

```css
.measure-bar {
    background: var(--mo-color-info);
}

.measure-caption {
    background: color-mix(in srgb, var(--mo-color-info) 12%, var(--mo-color-surface));
    color: color-mix(in srgb, var(--mo-color-info) 60%, var(--mo-color-text));
}

.selected-action {
    background: var(--mo-color-accent-solid);
    color: var(--mo-color-on-accent-solid);
}
```

- Prefer the shared `.mo-button` and `.mo-chip` variants for actions. Use the [theme pairing rules](theme-css-guide.md) for custom treatments. Check composited contrast on surface, page background and muted panels. Include hover, keyboard focus, selected, pressed and zero-count states.
- Derive each dot, ring and halo from the same indicator role. Keep native disabled treatment intact.
- When deriving fills/inks from a shared role variable such as `--mo-vl-role`, declare the fallback default inside `:where()` (zero specificity) so single-class role modifiers (`mo-vl-role--info`, `mo-vl-role--warning`, …) win regardless of order. An `:is()` default carries class specificity and silently repaints every mark in the primary hue.

### Gradient policy

Allowed:

- A single-hue tonal wash derived from one palette role fading into surface behind a feature region or identity masthead.
- Continuous-scale data visualization gradients with a documented mapping.
- Theme-owned brand marks and illustrations.
- Neutral hatching over unretained or unobserved intervals (a data pattern, not decorative gradient).

Disallowed: multi-hue decorative gradients, and gradients on controls, filters, table rows, dialogs, text, or dense evidence surfaces.

### Selection and surface edge accents

Never pair a thickened inline-start accent border (`border-left` / `border-inline-start` >= `2px`, or `box-shadow: inset 2px+ 0 0`) with a rounded corner (`border-radius > 0`) or with the first/last row of a rounded `overflow: hidden` container where clipping creates curved slivers. This applies to selected list items, pickers, cards, callouts, notices, and highlighted form rows.

Choose a corner-clean alternative suited to component density:

- Soft tonal fill with role-tinted ink and a check mark, status dot, or icon (lists, menus, rails).
- Elevated surface with a uniform full-perimeter hairline ring (`inset 0 0 0 1px color-mix(...)`) and optional `--mo-shadow-rest` (pickers, cards, callouts, emphasized rows).
- Detached inset vertical pill (`::before`) kept clear of corner radii (shell tree), or an internal badge, swatch, icon tile, or header tint.
- Straight flush left accent bar strictly on square (`border-radius: 0`) rows that never touch a rounded corner.

## Scale tiers

| Tier | Starting treatment |
| --- | --- |
| Display | One feature value per view: 56–84px, weight 250–350, tight negative tracking, tabular numerals, unit at ~1/3 size in secondary ink |
| Page title | 26–32px, weight 600, tracking ~−0.02em |
| Section title | 16–18px, weight 600 |
| Lede and evidence | 13–14px, weight 400; record names 13.5px weight 500 |
| Metadata | 11.5–12.5px in secondary/tertiary ink (never below 11.5px Latin or 12px CJK) |
| Diagnostic values | Durations, IDs, offsets, ranks in diagnostic monospace at ~0.92em, right-aligned in columns |

Use the theme's interface, display, and diagnostic font roles; keep display numerals in the interface family at light weight so they read as data.

## Component vocabulary

Reuse existing shared implementations in the [shared visual component guide](../../monica-ui-components/references/visual-components.md) before introducing page-local copies; consolidate missing reusable contracts once using [prototype replication](prototype-replication.md). Keep native interaction primitives and match the prototype's solid/tonal/outlined/text action hierarchy without turning outlined/text into a blanket default.

- **Masthead:** Crumb, page title, status line (dot + soft halo, revision, copyable identity chip, capture time), and action group with one filled primary action.
- **Signature surface:** Scoping controls, feature value + lede, and signature in one surface; working evidence follows as a separate surface.
- **Feature value & lede:** Display numeral/unit plus one-sentence finding with soft-fill inline **value marks**.
- **Fact grid:** Contiguous `2×2` or `1×4` facts sharing one outer border and hairline internal dividers (not separate cards).
- **Lanes & outcome lanes:** Real-axis time lanes with scope brackets, threshold flag, hover crosshair readout, and keyboard selection; for skewed state counts, per-state outcome lanes on stated peaks with lighter partial buckets, distinct rare-state marks, hover-free bucket table, drag-range/zoom, and arrow-key navigation.
- **Retention marks:** Neutral hatch over unretained intervals plus dashed boundary flag marking completeness start; label adjacent counts "retained".
- **Composition matrix:** Two real categories as rows/columns with one worst-severity mark per record and header counts; clicking headers filters and clicking marks opens the record (roving-tabindex grid; labelled lines on phone).
- **Two-role meter & dot distribution:** 6px stacked bar on one shared scale with diagnostic captions beneath; or small role-tinted squares with exact row counts.
- **Ranked ledger:** Mono rank, record name, provenance metadata/capability badges, meter, right-aligned total, chevron, Top-N expand control, and remainder footer. Supply stable keys independent of simple type names; disabled status must never disable inspection.
- **Spine:** Compact ring nodes with role dots, fine connector, subject + single sublabel (using concrete operation/work name with module/activity provenance), and right-aligned duration; wrap long identities without adding competing badge rows.
- **Semantic callout & provenance table:** Soft state fill + tinted icon tile + title + linked body; provenance table compares declared, override, and effective values with revision (stacking on narrow widths).
- **Filter chips & inspector sheet:** Pill toggles obeying the [semantic filter contract](monica-workbench-design-language.md#preserve-semantic-color-in-status-filters); full-height right-edge square `MoSideSheet` with blurred scrim and padded tab content wrapper.
- Keep icon strokes consistent at 16–18px. A native `select` works for a compact list of choices. If a choice commits a navigation or business action, separate exploration from commitment with an explicit action or an acknowledged selection. Verify arrow movement, Enter and Escape using the [interaction contract](../../monica-ui-components/references/primitives.md).

## Theme mapping

The same role map and scale tiers apply across themes. Default pairs violet and information hues with cool light or Zinc/Indigo dark surfaces. Grove pairs forest with warm stone. Expressive themes vary type, texture, borders and radii. Check Default and Grove in both modes, then an expressive theme. Shared palette or control changes warrant sampling every theme and mode.

## Richness review

Compare each updated page side by side against its previous capture before completion:

- First viewport displays a real-evidence signature region.
- At least two categorical roles plus neutral apply consistently across regions (with legend when non-obvious).
- Exactly one display-scale value or statement appears per view, with a data-backed finding sentence where supported.
- Repeated facts use rows, strips, or ledgers rather than card grids; empty states stay compact.
- Shared vocabulary components are reused rather than duplicated.
- The page reads as a deliberately composed workspace for its domain rather than generic panels swapping numbers.

For timing signatures, group detailed records into a small set of meaningful lanes before exposing individual stages on demand, drawing intervals from real offsets (including concurrency). Never treat an aggregate sum as elapsed wall time or plot values with incompatible origins on one axis without verified origin translation.
