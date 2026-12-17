# Audit theme and display contracts

## P3 — Theme bypass, visual-language drift, or prototype-fidelity loss

Indicators:
- Inline `Style=` / `style=` attributes for layout or visuals
- Hardcoded color, shadow paint, or background values instead of MudBlazor parameters, `var(--mud-palette-*)`, or approved `var(--mo-color-*)` tokens; deliberate component-owned spacing and shape measurements are valid
- Semantically distinct statuses, severities, categories, or progress states collapse into visually identical neutral surfaces when scanability requires differentiation
- Multiple hierarchy levels and semantic states rely on the same neutral surface plus one accent, producing a flat or monotonous page
- The page has no task-specific information hierarchy, or copies an accepted page's regions without a corresponding decision, evidence, or action
- Readable descriptions and record names shrink into 10–11px metadata, or excessive bold text makes all hierarchy levels compete
- A filtered list silently changes the meaning of a whole-scope summary, or empty/missing coverage is presented as success without evidence
- Knowledge/RAG source preview, indexing, or chunk inspection uses a global document-path match instead of the recorded source kind/group; duplicate Markdown paths or an uploaded ID collision can silently borrow another source
- Retrieval results show the edited controls as their submitted scope, hybrid ranking as similarity percentage, or representative vector validation as exhaustive coverage; stale selected-base aggregates disagree with the latest persisted metadata after queue finalization
- Light or dark mode is excessively dark, low-contrast, or monotone, so canvas, structural surfaces, borders, text hierarchy, or semantic states collapse together
- Supporting prose or captions select MudBlazor's Secondary accent, whose native important color utility overrides the intended text role; inspect the actual computed cascade using the owning [theme guidance](../../monica-ui-development/references/theme-css-guide.md#2-keep-palette-ownership-in-c)
- Success, warning, error, information, selection, and runtime states are not meaningfully differentiated when the task requires rapid scanning
- Every selected status filter is repainted Primary, losing the distinct semantic meanings visible before selection
- A row status, badge, or filter derives paint from record presence, registration count, or another state axis instead of the actual displayed status
- Default, selected, or zero-count status labels, counts, icons, or necessary control boundaries fail contrast; opacity makes an available zero-count option unreadable, or its zero is styled as an active alert
- Repeated facts, properties, metrics, or records are each wrapped in cards instead of rows, lists, definition groups, or tables
- A control, filter, row, dialog, or text uses a gradient, or a feature wash uses more than one hue, outside the [gradient policy](../../monica-ui-development/references/monica-visual-language.md#gradient-policy)
- The page has no signature region, uses a single accent where its data has several categories, or applies category colors inconsistently between its signature, ledger, and inspector; see the [visual language](../../monica-ui-development/references/monica-visual-language.md)
- Unrelated effects compete as the page's signature treatment, or a glow/pattern has no clear role in the page's intentional visual plan
- Color, depth, or illustration obscures evidence, lowers contrast, or makes semantic states hard to distinguish; a decorative chart or graphic implies unsupported data, history, or coverage
- A rate, score, trend, or percentile has no domain definition, population, or window, or a judgment such as "overrunning" has no written rule; see the design method (`$monica-ui-design` → `references/design-method.md#3-define-every-judgment`)
- A uniformly neutral composition erases useful identity and hierarchy even though its geometry and token usage are correct
- Actionable controls, rows, or cards lack visible hover, focus, pressed, or selected feedback
- A compound search exposes Clear in an empty field, puts it beyond Apply, or clears unrelated filters when the user clears its text
- Equal-role swatches have unequal dimensions or sit off the visible text center, or a severity marker changes shape between a legend, filter and evidence badge
- An expected glyph appears bare or a structural card becomes transparent because prototype class names lack a production style owner. Check the icon backing and card surface in the actual page and portal DOM.
- A shared cursor menu retains a different row height, icon scale or separator layout when opened through right click and the row action button
- Informational surfaces translate, scale, change the cursor, or use strong lift on hover, falsely implying an unavailable action; subtle border, tonal, or low-shadow spatial-focus feedback is valid
- Motion uses large travel, bouncing, repeated flourishes, continuous ambient effects, or ignores `prefers-reduced-motion`
- A surface stacks unrelated decorative cues, or repeated strong treatments give every region equal prominence without serving the page's hierarchy
- The same accent rail is repeated across unrelated card groups, replaces a clearer page-specific outline/icon/badge treatment, or appears where it encodes no additional status or category meaning
- A rounded selectable item, card, callout, notice, or first/last row inside a rounded `overflow: hidden` container uses a thickened left/inline-start border (`>= 2px`) or `inset 2px+ 0 0` shadow that clips along the rounded corners, violating [selection and surface edge accents](../../monica-ui-development/references/monica-visual-language.md#selection-and-surface-edge-accents)
- Border radii drift from the theme baseline without an intentional component contract, grow across nested surfaces, or global theme selectors override component-owned geometry
- The implementation loses the prototype's typography, density, spacing rhythm, composition, surface roles, width utilization, or responsive reflow
- Prototype acceptance checks only wide and phone layouts or lack matched owner widths; intermediate native breakpoints silently change the layout, or small repeated markers, icon tiles, badges and selected segments differ without rendered measurements
- A compact control's wrapper appears aligned while its painted input, adornment, minimum height, or native margin changes the toolbar geometry. Inspect wrapper and native focus paint together in both themes. Open the popup and check its alignment against the full visible trigger.
- A table cell merges independent state and severity into one paint role, or a portaled inspector's title badges, actions and tabs drift onto different gutters; compare the actual combined state and the stationary-to-scrolling boundary in the adopted design
- Interface, hierarchy, and diagnostic text have no deliberate font-role separation, or monospace is used broadly as decoration
- A font declared by the prototype/source is missing from local WOFF2 assets, lacks `@font-face`, fails offline, has no explicit fallback stack/CJK coverage, or is silently replaced by a fallback
- Native text looks heavier at the same computed weight because a static face is synthesized. At native scale compare the declared weight range and synthesis for the actual faces on body copy, diagnostic identifiers, and portaled controls, alongside font size and line height.
- Component CSS repainting global MudBlazor behavior that should be consistent across modules
- Each new operational page family introduces another contextual route-tab perimeter, category palette, underline, or phone-tile layout instead of reusing the shared workbench navigation language
- Peer destinations are split between a family route rail and a second full-width tab rail, creating unnecessary navigation depth
- A tab frame or structural panel borrows translucent hover paint without an intentional opaque surface, producing mismatched bar/body backgrounds in a selectable theme
- Component CSS painting route `.active`, `:hover`, or `:focus` states for menu items, nav links, or list items that are themed globally
- Dark-mode overrides inside component CSS (`[data-theme*="dark"]` in `.razor.css`)

Fix: use the shared [working-interface language](../../monica-ui-development/references/monica-workbench-design-language.md) to rebuild the page around its actual decision, evidence, and actions. Restore readable text, honest summary scope, intentional surface roles, and appropriate list/fact structures. Apply the selected theme's palette and font roles while preserving accepted component geometry and useful interaction feedback. A signature region, a multi-role color map, and scale contrast strengthen identity and hierarchy; remove off-policy gradients and unsupported decorative evidence. Follow the owning [semantic-filter contract](../../monica-ui-development/references/monica-workbench-design-language.md#preserve-semantic-color-in-status-filters), then measure actual default, selected, zero-count, hover, and focus states in light and dark modes. Verify simultaneous semantic selections remain distinguishable rather than merely checking a single Primary option. Audit visible normal-sized text throughout expanded details, validation messages, and both diff panes, including line numbers; a small sample of headings or selected element types can miss low-contrast labels.

For native filled actions, inspect the actual foreground/background pair at rest, hover, focus, and press: a passing base palette pair does not prove the rendered interaction passes. Include dynamic ripple descendants, state layers and pseudo-elements in held-state paint; computed button/ancestor backgrounds alone can miss an opaque label over a low-contrast composite. Retain unchanged native screenshots and inspect solid interior/label pixels separately from the base-color sample; see the [held ripple contract](../../monica-ui-development/references/theme-authoring-pitfalls.md#13-a-held-ripple-changes-the-rendered-action-background). Verify compiled selector specificity when a local correction competes with a child component or theme rule, and retain native disabled and focus behavior. Use short purposeful motion, test reduced motion, verify local fonts and fallbacks, and compare the prototype with real browser states. Keep component-owned layout and token-based presentation in component CSS; move only shared MudBlazor behavior to theme CSS.

## P4 — Private component classes that force theme coupling

Indicators:
- Custom CSS classes on menu surfaces, row items, or overlay panels (e.g. `.my-dropdown`, `.custom-flyout-item`) that are also targeted in theme files
- Theme files containing selectors for these private component classes
- Grep theme files for the private class name to confirm coupling
- Pages reproduce a shared value mark, filter, or other visual primitive with local CSS, or consume the shared component and override its internal geometry or paint through broad descendant selectors
- An extraction adds a shared wrapper while leaving duplicate render helpers and retired styles in callers

Fix: remove theme coupling. If the class is only used by the owning component, keep it in the component's `.razor.css`. Promote a hook to shared CSS only when multiple components intentionally share the same layout contract. Consult the [shared component selection guide](../../monica-ui-components/references/visual-components.md) and verify that equivalent callers use the owner without restyling its internals. Complete extraction by removing replaced implementations; follow the [consolidation workflow](../../monica-ui-development/references/prototype-replication.md) and verify representative callers when a shared default changes.

## P5 — Duplicate utility or raw CLR type-display logic

Indicators:
- Text-resolution helpers like `GetItemText(NavigationItem)` duplicated across components instead of using `NavigationItem.ResolveDisplayText(localizer)`
- Manual route-matching wrappers instead of `NavigationRouteMatcher.GetActiveClass()`
- Repeated localization key lookup patterns that could use shared model methods
- Ordinary UI labels, tooltips, table cells, or drawer details receive type names from `Type.FullName`, `Type.AssemblyQualifiedName`, or `Type.ToString()`, exposing CLR generic backticks, `[[...]]` assembly-qualified arguments, version, culture, or public-key-token metadata
- Razor components format `System.Type` locally instead of receiving one normalized display value from the producing diagnostics, facade, view-model, or state boundary

Fix: use the shared utilities in `src/UI/Monica.UI/Shell/Support/` and methods on `src/UI/Monica.UI/Shell/Models/NavigationItem`. Format user-visible CLR type identities with `Monica.Core.Diagnostics.TypeDisplayExtensions.GetCleanFullName()` at the producing boundary, then pass the clean string to Razor. Include generic array parameters in the review: vectors, rectangular arrays and jagged arrays must retain their shape without assembly serialization syntax. Shared formatter behavior belongs in non-rendering tests of its owner, not duplicated Razor formatting. Do not expose assembly-qualified type identity in ordinary UI. Showing an assembly name or identity remains valid when assembly loading, binding, inventory, or module provenance is the explicit subject of the view.

Captured source text has its own fidelity contract. In a stack trace, raw exception capture or code reader, preserve complete original identifiers, punctuation, whitespace and unknown syntax as encoded evidence. Type-display normalization and best-effort parser reconstruction must not rewrite that source. Check visible final text and exact admitted copy payload, and inspect native Copy focus and truthful failure in the reader's real calling dialog. Parsed row counts or flat inner-marker indices do not establish complete frame counts or exception causality.
