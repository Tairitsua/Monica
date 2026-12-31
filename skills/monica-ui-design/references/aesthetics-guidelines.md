# Build and verify a browser prototype

Use the [design method](design-method.md) to choose a working slice. When exploring alternatives, vary how the user reads, investigates and acts.

## Workspace

Locate the project's active design workspace and read its instructions. Confirm the selected revision, route and shared assets. Distinguish a candidate, the accepted draft and the current product. Preserve earlier work. A standalone sketch is enough for a narrow question.

## Fixtures

Use authorized, sanitized observations or clearly synthetic records. Share a session across sibling routes so simulated writes carry through without touching a live system. Keep identities and time reproducible. Include sparse, dense, failing and long-label examples. Identify the operation behind each action and flag unavailable data. For clocks see `$monica-ui-components` → `references/time-display.md#prototype-time-display`.

## Interactions

Make filters, selections, validation, pending and recovery states work. Exercise [state transitions](design-method.md#6-model-actions-and-state-transitions) with pointer and keyboard, including Back and Forward with a filter and an open record.

## Inspectors and drawers

Distinguish a persistent rail from a modal drawer. For Product follow the application's design or `$monica-ui-components` → `references/primitives.md`. For Console see `$monica-ui-components` → `references/visual-components.md#modal-evidence-side-sheets`. Open after scrolling. Check fixed controls, scrolling content, nested confirmation, Escape, backdrop behavior and focus return with and without an opener.

## Reflow

Inspect usable width with the sidebar expanded and collapsed, near the layout transition and on a phone. Check short viewports, zoom and long translations. Keep the next action reachable. For Console see `$monica-ui-development` → `references/monica-workbench-design-language.md#design-responsive-and-scroll-ownership-explicitly`.

## Color, type and assets

Use local licensed assets and the document's roles. Check actual font weights, icon strokes, selected surfaces and contrast on real backgrounds. Draw distinctive artwork in the page when a stock icon loses its meaning or character. Keep text legible and motion optional. For Console see `$monica-ui-development` → `references/monica-visual-language.md`.

## Verification

Run available smoke checks and inspect the rendered result at native scale. Review the whole composition and the details that distinguish it. Check both modes where supported. Resolve awkward spacing, indistinct states and clipping before handing it off.

## Design note and handoff

Use the page family's existing design note or include a short handoff with a sketch. Record the exact source revision, route, scene, panel width, fixture origin and any unresolved differences with the live product. Include a full view and a close view of the most distinctive interaction.

Describe what to preserve, what may adapt and how to verify it. For example, on a service map the illustrated hub identifies both sides, the selected line meets its socket and a failed connection ends in a cross. The number of nodes can change. On a narrow screen the direction and failure must still be clear. Link to the artwork and state logic so the implementer can reproduce both.

For implementation follow `$monica-ui-development` → `references/prototype-replication.md`.
