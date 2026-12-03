---
name: monica-ui-development
description: Implement Monica Blazor and MudBlazor v9 components, faithfully replicate prototypes, and consolidate reusable UI assets. Covers pages, themes, CSS isolation, local assets, browser storage, and async lifecycle; consumers configuring UI modules use monica-infra-ui.
---

# Monica UI Development

Use `$monica-architecture` for framework UI module boundaries, `$monica-application-ui` + `$monica-application-ui-development` for business application pages (reusing mechanics here without framework module/Facade or Shell geometry), `$monica-ui-localization` for strings/resources, `$monica-ui-audit` for compliance reviews, and `$monica-infra-ui` for host registration.

## Core Rules

- **Reuse before creating:** Check shared components in `$monica-ui-components` (`MoSideSheet`, `MoContentState`, `MoTimeFormatter`, `MoJson`, `MoIcons`, etc.) before creating local variants.
- **Scoped CSS & MudBlazor v9:** Put layout/presentation in `.razor.css`; cross component boundaries from a real HTML wrapper with `::deep`. Use MudBlazor primitives for dialogs, menus, drawers, and popovers with v9 async APIs (`ShowAsync`, `ShowMessageBoxAsync`).
- **Tokens & offline assets:** Use MudBlazor palette variables and approved `--mo-color-*` tokens only (no hardcoded colors); validate with `scripts/validate_ui_theme_tokens.py`. Ship all runtime assets locally as WOFF2 (never TTF/OTF or external CDNs).
- **Safe async lifecycle:** Load data in `OnInitializedAsync`/`OnParametersSetAsync`, run DOM interop in `OnAfterRenderAsync`, cancel and drain owned tasks on retirement, observe late JS imports/dialog opens, and never mutate DOM from `DisposeAsync`. Persist UI state via `IBrowserStorage` (`mo:` prefix).

## Task Routing

### Design Language & Prototype Replication

| Task | Read |
| --- | --- |
| Signature region, color roles, scale tiers, visual vocabulary | [Visual language](references/monica-visual-language.md) |
| Task analysis, evidence honesty, responsive/scroll ownership, acceptance | [Working-interface language](references/monica-workbench-design-language.md) |
| Replicating accepted prototypes & consolidating shared UI assets | [Prototype replication](references/prototype-replication.md) |
| Selecting existing shared visual components, states, time, JSON, icons | [Visual components](../monica-ui-components/references/visual-components.md), [Content states](../monica-ui-components/references/content-states.md), [Time display](../monica-ui-components/references/time-display.md), [JSON](../monica-ui-components/references/json.md), [Icons](../monica-ui-components/references/icons.md) |

### Blazor, MudBlazor v9 & State Mechanics

| Task | Read |
| --- | --- |
| Component bindings, dialogs, async lifetime, JS interop, ARIA, focus | [Blazor best practices](references/blazor-best-practices.md) |
| Polling / auto-refresh page ownership | [Auto-refresh pattern](references/auto-refresh-page-pattern.md) |
| Persisting UI preferences (`IBrowserStorage`, `mo:` keys) | [Browser storage guide](references/browser-storage-guide.md) |
| Adaptive `MudTable`/`MudDataGrid` columns, ellipsis, responsive reflow | [Adaptive list/table pattern](references/adaptive-mudblazor-list-table-pattern.md) |
| Scoped `.razor.css` / `::deep` selectors not matching live DOM | [CSS isolation workflow](references/css-isolation-fix-workflow.md) |
| MudBlazor input converters, selections, table attributes, and component methods | [MudBlazor component APIs](references/mudblazor-component-apis.md) |

### Theming, Icons, Offline Assets & Tooling

| Task | Read |
| --- | --- |
| Theme C#/CSS architecture, scrollbars, drawers, typography, layout hooks | [Theme CSS guide](references/theme-css-guide.md) |
| Precision Default or Grove theme contracts | [Precision Default](references/monica-precision-design-language.md), [Grove](references/monica-grove-design-language.md) |
| Known theme regressions (`MudTabs`, `MudDataGrid`, `mo-self-painted`, ripples) | [Theme authoring pitfalls](references/theme-authoring-pitfalls.md) |
| Adding icons to `MoIcons` / importing Lucide snapshots | [MoIcon authoring](references/moicon-authoring.md) |
| Offline/intranet assets, WOFF2 fonts, provenance, font subsetting | [Offline requirements](references/offline-requirements.md) |
| MudBlazor dependency source lookup, CSS variable catalog, skill scripts | [Repository tooling](references/repository-tooling.md), [MudBlazor CSS variables](references/mudblazor-css-variables.md) |
