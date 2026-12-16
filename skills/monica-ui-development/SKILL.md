---
name: monica-ui-development
description: Implement Blazor interfaces with Monica host surfaces, native Console controls and headless primitives. Covers pages, prototype handoff, themes, CSS isolation, offline assets, browser storage and async component lifetime. Use monica-infra-ui for host registration.
---

# Monica UI Development

Use `$monica-architecture` for framework UI module boundaries, `$monica-application-ui` for business application pages (reusing mechanics here without framework module/Facade or Shell geometry), `$monica-ui-localization` for strings/resources, `$monica-ui-audit` for compliance reviews, and `$monica-infra-ui` for host registration.

## Core Rules

- **Reuse before creating:** Check shared components in `$monica-ui-components` (`MoSideSheet`, `MoContentState`, `MoTimeFormatter`, `MoJson`, `MoIcons`, etc.) before creating local variants.
- Choose the document first. A Product surface can own its markup and use `Monica.UI.Primitives` or `Monica.UI.Content` independently. Console controls and theme styles belong to `Monica.UI.Console`. Its public namespaces still start with `Monica.UI`. Adding a shell changes layout inside a document. A workbench can enter focus mode without moving to another document.
- Prefer native HTML with the shared Console classes. For keyboard and overlay behavior, start with the [interaction primitives](../monica-ui-components/references/primitives.md) and [shared controls](../monica-ui-components/references/visual-components.md). Scope local presentation in `.razor.css`. Use `::deep` only from a rendered owner to public child markup.
- Use the Console palette and public roles in component CSS. Run `python scripts/validate_ui_theme_tokens.py` from a Monica checkout. Ship local WOFF2 assets with their licenses.
- Load data during initialization or parameter changes. Start DOM interop after render. Stop admission, cancel and drain owned work during retirement. Let the browser retire detached DOM. Console preferences use `IBrowserStorage` and the `mo:` key prefix.

## Task Routing

### Design Language & Prototype Replication

| Task | Read |
| --- | --- |
| Signature region, color roles, scale tiers, visual vocabulary | [Visual language](references/monica-visual-language.md) |
| Task analysis, evidence honesty, responsive/scroll ownership, acceptance | [Working-interface language](references/monica-workbench-design-language.md) |
| Replicating accepted prototypes & consolidating shared UI assets | [Prototype replication](references/prototype-replication.md) |
| Selecting existing shared visual components, states, time, JSON, icons | [Visual components](../monica-ui-components/references/visual-components.md), [Content states](../monica-ui-components/references/content-states.md), [Time display](../monica-ui-components/references/time-display.md), [JSON](../monica-ui-components/references/json.md), [Icons](../monica-ui-components/references/icons.md) |

### Blazor controls and state

| Task | Read |
| --- | --- |
| Component bindings, dialogs, async lifetime, JS interop, ARIA, focus | [Blazor best practices](references/blazor-best-practices.md) |
| Polling / auto-refresh page ownership | [Auto-refresh pattern](references/auto-refresh-page-pattern.md) |
| Persisting UI preferences (`IBrowserStorage`, `mo:` keys) | [Browser storage guide](references/browser-storage-guide.md) |
| Adaptive native tables, server paging, sorting, selection and reflow | [Adaptive lists and tables](references/adaptive-list-table-pattern.md) |
| Scoped `.razor.css` / `::deep` selectors not matching live DOM | [CSS isolation workflow](references/css-isolation-fix-workflow.md) |
| Form drafts, date and time precision, URL-only filters, search and browser checks | [Native controls](references/native-controls.md) |

### Theming, Icons, Offline Assets & Tooling

| Task | Read |
| --- | --- |
| Document appearance, preview scopes, colors, typography and scrollbars | [Theme CSS guide](references/theme-css-guide.md) |
| Precision Default or Grove theme contracts | [Precision Default](references/monica-precision-design-language.md), [Grove](references/monica-grove-design-language.md) |
| First paint, contrast, clipping, overlays and switching regressions | [Theme authoring pitfalls](references/theme-authoring-pitfalls.md) |
| Adding icons to `MoIcons` / importing Lucide snapshots | [MoIcon authoring](references/moicon-authoring.md) |
| Offline/intranet assets, WOFF2 fonts, provenance, font subsetting | [Offline requirements](references/offline-requirements.md) |
| Palette validator, offline font scripts and repository discovery | [Repository tooling](references/repository-tooling.md) |
