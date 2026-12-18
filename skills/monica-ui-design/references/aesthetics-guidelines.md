# Build and verify a browser prototype

Use the [route question and action contract](design-method.md) to choose the smallest working example. If several directions are requested, vary what the user sees first, how they investigate and how they act.

## Workspace

Use the designated prototype workspace, including a separate design repository when the project uses one. Follow its README and agent guide, register the route and reuse its fixtures, page family and shared controls. For an unassigned sketch, use `.ui-design/{feature}/`. A single HTML file can be enough for a narrow question.

Before redesigning an existing page, capture the current route, persona, controls and state transitions. Include changes since the accepted draft, matching evidence and outstanding differences in the brief. Preserve historical drafts.

Keep page-specific code and fixtures together. Share one session across sibling routes so a simulated write appears wherever the same record is read. Each route still owns its refresh and failure state. Separate data derivation, rendering and actions when they need independent review. Identify the real application operation or facade represented by each simulated action. Propose changes to shared workspace behavior explicitly.

## Fixtures

Choose representative counts, name lengths and distributions. Use authorized read-only observations or synthetic records. Remove identifying values before sharing. State which values were captured, derived or invented for the scenario.

- Anchor time and identities so a refresh extends the same history. Replay prototype actions into subsequent snapshots without writing to a real system.
- Include common and adverse cases such as empty results, a failed refresh, a changed record or an unknown deep link.
- Name missing data and any bounded query needed to supply it. Leave unsupported decisions open.
- Follow `$monica-ui-components` → `references/time-display.md#prototype-time-display` for time and timezone examples.

## Interactions

Exercise the [actual transitions](design-method.md#6-model-actions-and-state-transitions) from the design. Make filters update scoped results, selection open the correct record and dialogs validate before committing. Test Back and Forward with a search, a discrete filter and an open detail. Keep the application's established URL semantics.

Map each control to a native element, a shared component or a headless behavior. Specify labels, keyboard actions, precision, pending behavior and focus return. Browsers own the appearance of native date, time and select pickers.

## Inspectors and drawers

For Product, choose the application's own surface or `$monica-ui-components` → `references/primitives.md`. For a Console evidence sheet map the prototype to `MoSideSheet` in `$monica-ui-components` → `references/visual-components.md#modal-evidence-side-sheets`. Identify its title, stationary controls, scrolling body or paired `TabPanels` and optional footer. Preserve the shared geometry. Distinguish a persistent navigation rail from a modal mobile drawer.

Open the sheet after scrolling the underlying page. Check that its heading and Close control remain visible, its content scrolls and the keyboard stays within the active modal. Test nested confirmation, Escape, backdrop policy, route changes and focus return, including a link opened without a trigger.

## Reflow

Use the actual space available to the page. Account for sidebars, zoom, long translations and short viewports. A Product form can have a deliberate reading width. Use `$monica-ui-development` → `references/monica-workbench-design-language.md#design-responsive-and-scroll-ownership-explicitly` for workbench sizing and scrolling. Exercise a wide owner, a width near the actual layout transition and a phone. Inspect scroll dimensions, focus outlines, field insets and label alignment.

## Color, type and assets

Reuse the target document's roles and licensed local assets. In Console follow `$monica-ui-development` → `references/monica-visual-language.md` for scale, marker colors and rounded selection edges. Keep prototype palette changes separate from the registered theme. Check readable text and indicators on their real backgrounds in supported modes.

## Verification

Run the workspace's smoke checks where available. Exercise the primary action, cancellation, failure and recovery with a keyboard and a pointer. Verify real content, empty and stale views, filters and direct links. Check supported languages, modes and layouts relevant to the change. Inspect browser errors, computed contrast, overflow and matched captures at native scale. Include the actual panel width in comparisons.

## Design note and handoff

Keep one `design.md` beside a page family's prototype and its before and after captures. For a small sketch include the same decisions in the handoff.

1. Name the owning document, route questions, what changed and why.
2. Describe the hierarchy, evidence, derivations, scope, refresh behavior and fixture provenance.
3. Map controls to production owners, resource keys and applicable theme roles.
4. List missing queries, differences from shipped behavior and unresolved decisions.
5. State which interactions and layouts were verified, what failed and what remains untested.

For implementation follow `$monica-ui-development` → `references/prototype-replication.md`.
