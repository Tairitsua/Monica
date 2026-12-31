# Implement an accepted prototype

Start with the accepted revision and the live route. Identify the state owner and inspect the actual design, including its markup, artwork, styles and behavior. If the handoff is sparse, infer what deserves to survive by comparing sibling pages and changing states yourself. Use `$monica-ui-design` → `references/aesthetics-guidelines.md#design-note-and-handoff` for the handoff.

Before coding, identify the few details that give the page its character or explain a state. These can include custom artwork, small status marks, type hierarchy, whitespace, connector geometry or restrained motion. Preserve those details through the implementation. Improve clear defects such as low contrast or lost focus. Explain material departures and their tradeoffs.

## Keep an existing workbench current

The running application owns current behavior. An accepted prototype records design intent at a point in time. Check permissions and later changes on both sides, including local edits to shared controls, scripts and translations.

| Change | Evidence and ownership |
| --- | --- |
| Performance or defect with unchanged presentation | Exercise the real route. Leave design assets alone. |
| Small visible correction | Check the affected width and refresh stale evidence. |
| New field, filter, action, permission or state | Update the maintained prototype, fixtures and authorized snapshot projection as applicable. |
| New or reorganized workflow | Prototype first with `$monica-ui-design`. Include recent implementation changes in the brief. |
| Removed capability | Clean up current entry points, fixtures and instructions. Retain history. |

For module origin, verify overview links, filters, inspector labels and graph emphasis with mixed and single-origin catalogs. Highlighting must preserve every edge.

Use source fingerprints and image differences to focus review. Record the route, versions, scene and gaps in the design workspace. Advance only reviewed baselines. Name any unavailable side and continue local checks.

## Map the accepted design to owners

| Prototype element | Implementation |
| --- | --- |
| Product field or action | Use the application's components and styles. Check [native controls](native-controls.md) for validation, draft semantics, time zones and precision. |
| Overlay, tab or complex selection | Choose [headless behavior](../../monica-ui-components/references/primitives.md) for caller-owned markup or a [Console component](../../monica-ui-components/references/visual-components.md) for a workbench. |
| Distinctive graphic or state treatment | Reuse accessible behavior and theme roles. Keep the page's own composition, SVG geometry, layers and state cues where a generic control loses them. Check how it looks with one item and many. |
| Count or warning | Trace the authorized source, scope and refresh path. Reuse available evidence. Avoid adding a privileged fetch or an expensive scan per tab. Keep unavailable data distinct from zero. |
| JSON, schema or request payload | Use [MoJson](../../monica-ui-components/references/json.md) where available. Preserve plain text for mixed content and use dedicated readers for logs, Markdown and diffs. |
| Domain calculation or command | Keep data access, scope and decisions with the feature. Identify missing query support and agree on any consequential change to the contract. |

## Extract, migrate, and delete

Check sibling callers and the shared component's defaults. When the semantics match, extend the owner with a narrow parameter, migrate equivalent callers together and remove replaced markup, CSS and helpers. Check routes, dynamic component references and production callers before deleting an old view. Retire its unused parameters, state, assets and paired resource keys together. Move behavior checks to the surviving owner when a test is the last caller. Use plain text for ordinary prose. Avoid styling through private descendants just to undo a shared component's appearance.

For example, `MoValueMark` emphasizes a value, `MoRichFinding` places numbered slots in a localized sentence, and the page chooses the facts. A badge, filter and command can share a color while requiring different behavior.

## Verify appearance and behavior separately

For Monica code changes follow the repository's standard build and test gate, including existing bUnit projects. Add UI rendering tests only on explicit request and protect behavior. Follow `$monica-unit-testing` for test selection. A consuming application follows its own checks.

### Paired visual fidelity checks

1. Compare each changed route at the same usable panel width, shell state, locale, theme and selection. Use equivalent records where possible. With different data, compare like states and distinguish population differences from missing presentation.
2. Read the full views side by side for hierarchy, rhythm, density and action emphasis. Inspect native-scale details for icon weight, baselines, borders, badges, paths and focus. Check a meaningful transition such as ordinary to selected to failed, including the detail below the fold. Check intermediate widths and narrow layouts.
3. Investigate visible differences in the DOM, computed styles and rendered SVG. For example, fewer nodes can reflect the fixture. Missing terminals, a generic replacement for a drawn hub or an arrow still pointing through a broken link are separate implementation decisions.
4. Repair unintentional losses at the owning component and repeat the same comparison. Keep representative pairs and note deliberate adaptations or unverified states. Passing behavioral checks alone leaves appearance unverified.

For Console use [workbench acceptance](monica-workbench-design-language.md#accept-each-page-on-real-evidence). Product follows the approved application design. Native picker chrome can vary across browsers. Check entry, clearing, precision and validation.

### Core interactive smoke paths

Exercise the primary action, refusal, failure and recovery. Reopen a saved item from its owner to check persistence. Select the relevant paths below.

| Area | Evidence |
| --- | --- |
| Copy | Exact identifier, denied clipboard fallback, localized feedback and continuing interactivity |
| Sheet | Enter from a row, Escape back to its opener, then Tab. Repeat with no opener on a direct link. |
| Navigation | Wrapping in both locales, Back and Forward and focus after a selection |
| Pagination | Empty, single and multiple pages, page-size change, bounds and preserved query |

Keep one-off screenshots and measurements with the task. Put reusable contract changes in the owning skill and repeatable failure signals in `$monica-ui-audit`.
