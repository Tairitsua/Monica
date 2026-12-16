# Replicate a prototype without accumulating parallel UI code

Use this workflow when implementing an accepted prototype or consolidating repeated UI patterns. The prototype defines hierarchy, density, grouping, and interaction; its raw HTML and browser chrome are not the component contract. Current source defines available evidence and behavior—resolve gaps explicitly instead of fabricating data to match a screenshot. The [working-interface language](monica-workbench-design-language.md) owns visual acceptance and containment; this reference owns asset selection and consolidation.

## Map the accepted design to owners

Before writing code, inspect the route, runtime states, native page, and state owner. Record a short task-local mapping (prototype element, existing owner, required behavior, real gaps) in `.tmp/`. Check the [shared visual component guide](../../monica-ui-components/references/visual-components.md) first, then inspect candidate components and callers in source.

Classify every difference:

- **Geometry or paint:** Measure prototype and native element at identical owner width, locale, theme, and state; fix the presentation owner.
- Preserve the field's meaning through implementation. Native `select`, `date`, `time` and `datetime-local` fields can ship when their keyboard model and precision fit. Check the open picker, nullability, seconds, time zone and validation. Use a [native draft or selection control](native-controls.md) when richer interaction is needed. Correct clipped focus, truncated selections or unequal insets and record the correction.
- **JSON evidence:** Use [MoJson](../../monica-ui-components/references/json.md) for JSON payloads, schemas, request arguments, and editable JSON drafts (even when the prototype renders plain text), keeping plain-text fallback for mixed content and leaving logs/prose/Markdown/diffs in their dedicated viewers. Check sibling drawers and tabs for the same pattern.
- **Reusable semantics:** Extend an existing shared component when multiple real callers share the contract and migrate them in the same change.
- **Business composition:** Keep module data access, state transitions, and aggregates inside the owning module; compose shared primitives around them.
- **Unavailable backend data:** Extend the backend boundary only if the task requires it—never invent history or healthy states.

## Extract, migrate, and delete

Extraction finishes only when callers use the shared owner and replaced local code is deleted. Search for legacy class names, helper fragments, duplicated CSS, and sibling variants, and remove dead code instead of wrapping it.

- Prefer narrow semantic parameters over page-name switches, style dictionaries, or screenshot-driven boolean flags.
- Keep responsibility boundaries sharp—for example, `MoValueMark` owns emphasis and linked-subject chips, `MoRichFinding` owns localized numbered slots, localization resources own sentence order, and the page owns meaning. Keep status badges, state filters, and command buttons separate because their semantics and keyboard models differ.
- Audit all existing callers before changing a shared component's default. Never consume an emphasized component and strip its paint with `::deep`; render plain text when plain text is intended.

## Verify appearance and behavior separately

Run repository build and non-UI test gates, then exercise primary, reverse, and failure flows in the live browser (for saves, reopen from the owner and verify persisted state). Do not add UI rendering tests for CSS classes, localized keys, or markup layout; add non-rendering unit tests only for new parsers, formatters, or pure state contracts.

### Paired visual fidelity checks

Use whole-page captures for orientation and native-scale paired crops at matched route, data scenario, selection, locale, theme, and usable component-owner width (including below-the-fold regions, open drawers, last rows, and alternate modes). Compare equivalent light/dark and narrow/intermediate/wide breakpoints:

- **Root & layout geometry:** Verify full shell-width usage, content insets (including nested dialog/sheet tabs), flush rounded-list inner radii on first/last/only rows, and stacked record/date-field label clearance.
- **Component layers & controls:** Inspect individual layers (icon glyphs/backings/alignment, marker shapes/optical centers, card sections, chart datum-to-tick alignment, compact dropdown height/intrinsic option width, compound search clear-before-apply behavior, and independent multi-signal cells). Verify rest, hover, focus, press, and disabled states across themes—a native `Small` or `Dense` flag does not guarantee Monica scale.
- **Inspectors and pickers.** Check where the component renders. A service-opened dialog inherits from the outlet. Native top-layer elements keep their DOM ancestry. Verify the stationary title, toolbar and tab insets, a single body scroll owner, focus return and scroll-position reset on tab changes. For an authored popup, compare its edges with the trigger and inspect the focus outline and shadow in both themes. For browser-owned pickers, test keyboard entry, clear, validation, seconds precision, timezone and Escape where supported. Platform picker chrome can differ.

### Core interactive smoke paths

Exercise each path whenever the corresponding controls exist:

- **Copy (`MoCopyButton`):** Copy a full identifier from masthead or sheet with Clipboard API available and unavailable/denied; verify localized feedback and continued circuit interactivity.
- **Sheet keyboard continuity:** Focus a record link, press Enter, verify initial sheet focus, press Escape, and confirm focus returns to the exact opener (so Tab advances from that row). Repeat from a direct detail URL with no opener.
- **Contextual navigation (`MoWorkbenchNavigation`):** Check natural wrapping, row count, and rail height at matched phone width in both locales.
- **Pagination (`MoCompactPager`):** Exercise zero, single, and multi-page states, range text, page-size selector, previous/next bounds, URL query preservation, and Escape dismissal from the last page inside a sheet.

## Close the review and maintain the guidance

Review user corrections alongside the verified before-and-after evidence. Turn any recurring or costly defect into a reusable check with an observable pass condition. Keep screenshots and one-off measurements with the task evidence.

Keep executable components in production code and consumer usage contracts in the owning `monica-ui-components` or `monica-infra-*` reference. Keep authoring workflows here, recurring audit checks in `monica-ui-audit`, and palette/signature grammar in `monica-visual-language.md`. Update existing guidance in place instead of creating duplicate manuals.

After a verified extraction or repeated defect, update the matching example, boundary, or check in the same change, then run the canonical skill validators, projection sync, and `scripts/check_knowledge_impact.py --base <base-ref>` documented in `CONTRIBUTING.md`.
