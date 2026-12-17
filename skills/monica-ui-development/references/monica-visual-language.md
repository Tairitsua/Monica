# Console visual language

Use this for Console composition across themes. Product follows its application's design. The [workbench guide](monica-workbench-design-language.md) covers scope, containment and acceptance. [Theme CSS](theme-css-guide.md) defines the public roles and their implementation.

## Five principles

1. Lead with the task. Give an overview one distinctive region built from real evidence. On a simple edit, denial or empty page the fields, explanation or recovery action can carry the hierarchy.
2. Give each meaningful category a consistent color and a second cue such as a label, icon or shape.
3. Use the [type scale](#scale-tiers) to distinguish the decision, supporting evidence and metadata.
4. Where the data supports a finding, connect it to the responsible record. Keep the population and window visible.
5. Group related facts on a shared surface with fine dividers. Reserve strong elevation for overlays.

## Color system

Map meaning before picking a hue. For several real categories, distribute the appropriate roles consistently across marks, legends, summaries and inspectors. Keep a simple view neutral when one accent conveys all the relevant distinctions.

| Meaning | Console role |
| --- | --- |
| Selection or primary action | Accent |
| Other contributions | Info, secondary or the theme's third role |
| Baseline or host context | Input border and muted text |
| Status | The domain's success, warning, error, info or neutral mapping |

Use [documented color pairs](theme-css-guide.md#color-roles). A dot can use the original role hue while its small label needs stronger ink. Derive a ring and halo from the same role. For an overridable default such as `--mo-vl-role` use `:where()` so single-class modifiers win independently of order. Check [composited contrast](theme-authoring-pitfalls.md#text-and-interaction-contrast).

### Gradient policy

Allow a single role fading into the surface behind a masthead or feature, a documented continuous data scale, or theme-owned brand artwork. A neutral hatch can mark missing observations. Keep controls, rows, filters, dialogs, text and dense evidence surfaces free of decorative gradients.

### Selection and surface edge accents

A thick inline-start border or inset stripe of 2px or more produces curved slivers at rounded corners, including the first and last rows clipped by a rounded parent. Use a tonal fill with a check, a uniform hairline ring, a detached pill clear of the radius, an icon tile or a tinted header. Reserve flush stripes for square edges. Keep selection distinct from status and [filter state](monica-workbench-design-language.md#preserve-semantic-color-in-status-filters).

## Scale tiers

| Role | Starting treatment |
| --- | --- |
| Featured decision, when useful | One 56–84px value, weight 250–350, tight tracking and tabular numerals. Set the unit near one third of the value size. |
| Page title | 26–32px, weight 600, tracking around −0.02em |
| Section title | 16–18px, weight 600 |
| Evidence | 13–14px, weight 400. Record names can use weight 500. |
| Metadata | 11.5–12.5px. Keep Latin at least 11.5px and CJK at least 12px. |
| Diagnostic values | Monospace for IDs, durations, ranks and offsets. Align numeric columns at the end. |

Use the theme's [font roles](theme-css-guide.md#shared-typography-roles). Set large numerals in the interface family. Check actual glyphs in each locale and available width.

## Component vocabulary

Choose the structure that answers the question. Consult the [component catalog](../../monica-ui-components/references/visual-components.md) before extending a shared part.

| Evidence | Composition and interaction |
| --- | --- |
| Identity and decision | Title, status, capture time and grouped actions. Give the main action clear priority. An optional finding can link a subject and emphasize its value. |
| Readiness and provenance | Contiguous fact grid, linked affected records, or a table comparing declared, override and effective values with revision. |
| Timing and schedules | Related lanes on a verified common clock. Keep true offsets and concurrency. Separate retained history, capture time and projected work. Hatch missing history and mark the completeness boundary. |
| Unequal outcome counts | Label each lane's peak and partial buckets. Use distinct marks for rare states. Provide exact keyboard and touch readouts. |
| Two real categories | A matrix with one mark per record, headers that filter the inventory and keyboard navigation. Reflow into labelled lines on a phone. |
| Inventory or rank | Record identity, provenance, proportional meter, aligned total and remainder beyond Top N. Preserve inspection of disabled records. |
| Topology or sequence | Role-coded nodes with an inspector, or a compact spine of operation names, provenance and durations. |
| Configuration | Selected identity above grouped fields. Put validation beside the value and distinguish staged and effective state. |

## Theme mapping

Keep semantic roles stable between [Precision Default](monica-precision-design-language.md), [Grove](monica-grove-design-language.md) and expressive themes. Let each theme choose its fonts, borders, radii and texture.

## Richness review

Compare equivalent captures. Can the user find the main task, read exact values, distinguish real categories without relying on color and reach the next action? Remove repeated counters and unsupported conclusions. Keep empty states compact. Check the [relevant layouts and themes](monica-workbench-design-language.md#accept-each-page-on-real-evidence).
