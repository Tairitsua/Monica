# Implement an accepted prototype

Start with the target document, route and state owner. Match the approved hierarchy, density, spacing, actions and surface roles. Verify what live data and permissions support. Record gaps that affect the task.

## Map the accepted design to owners

| Prototype element | Implementation |
| --- | --- |
| Product field or action | Use the application's components and styles. Check [native controls](native-controls.md) for validation, draft semantics, time zones and precision. |
| Overlay, tab or complex selection | Choose [headless behavior](../../monica-ui-components/references/primitives.md) for caller-owned markup or a [Console component](../../monica-ui-components/references/visual-components.md) for a workbench. |
| JSON, schema or request payload | Use [MoJson](../../monica-ui-components/references/json.md) where available. Preserve plain text for mixed content and use dedicated readers for logs, Markdown and diffs. |
| Domain calculation or command | Keep data access, scope and decisions with the feature. Identify missing query support and agree on any consequential change to the contract. |

## Extract, migrate, and delete

Check sibling callers and the shared component's defaults. When the semantics match, extend the owner with a narrow parameter, migrate equivalent callers together and remove replaced markup, CSS and helpers. Use plain text for ordinary prose. Avoid styling through private descendants just to undo a shared component's appearance.

For example, `MoValueMark` emphasizes a value, `MoRichFinding` places numbered slots in a localized sentence, and the page chooses the facts. A badge, filter and command can share a color while requiring different behavior.

## Verify appearance and behavior separately

For Monica code changes follow the repository's standard build and test gate, including existing bUnit projects. Add UI rendering tests only on explicit request and protect behavior. Follow `$monica-unit-testing` for test selection. A consuming application follows its own checks.

### Paired visual fidelity checks

Compare the same route, data, selection, locale, theme and usable owner width. Use whole-page captures for composition and native-scale crops for details. Inspect computed values where the pictures differ.

- Check below the fold, open overlays, each tab's insets, first and last rows, focus outlines and label clearance.
- Compare icon alignment, control height, chart labels and actual value visibility across supported widths. A browser-owned picker's exact chrome varies. Verify entry, clearing, precision and validation.
- For a Console redesign use [workbench acceptance](monica-workbench-design-language.md#accept-each-page-on-real-evidence). Product follows the approved application design.

### Core interactive smoke paths

Exercise the primary action, refusal, failure and recovery. Reopen a saved item from its owner to check persistence. Select the relevant paths below.

| Area | Evidence |
| --- | --- |
| Copy | Exact identifier, denied clipboard fallback, localized feedback and continuing interactivity |
| Sheet | Enter from a row, Escape back to its opener, then Tab. Repeat with no opener on a direct link. |
| Navigation | Wrapping in both locales, Back and Forward and focus after a selection |
| Pagination | Empty, single and multiple pages, page-size change, bounds and preserved query |

Keep one-off screenshots and measurements with the task. Put reusable contract changes in the owning skill and repeatable failure signals in `$monica-ui-audit`.
