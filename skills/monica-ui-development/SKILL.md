---
name: monica-ui-development
description: Implement or debug Monica Blazor pages, forms, tables, component lifetime, CSS isolation, Console themes and local assets. Use monica-infra-ui for host registration and monica-application-ui for business application boundaries.
---

# Monica UI development

Identify the document before choosing styles or services. **Product** owns its layout and design. Start with native HTML and the application's styles. Add [headless behavior](../monica-ui-components/references/primitives.md) or Content only when needed. **Console** supplies shared controls and theme roles. Its optional shell owns layout. Focus mode stays within the workbench.

Use `$monica-application-ui` for business features, `$monica-architecture` for framework boundaries and `$monica-infra-ui` for document registration and access. For a review start with `$monica-ui-audit`. Use `$monica-ui-localization` when text or resources change.

## Implement the interaction

| Task | Read |
| --- | --- |
| Add or rename a Console page, link workbenches or group navigation | `$monica-infra-ui` → `references/shell-and-access.md#name-and-link-console-workbenches` |
| Replicate a prototype, check visual fidelity or consolidate workbench components | [Design handoff, implementation and matched review](references/prototype-replication.md) |
| Choose inputs, preserve numeric drafts or handle local time | [Native controls](references/native-controls.md) · [Numeric drafts](references/native-controls.md#preserve-an-editable-numeric-draft) |
| Apply Console queries and preserve history | [URL filters](references/native-controls.md#compose-url-filters) |
| Implement reflow, sorting, server paging or selection | [Lists and tables](references/adaptive-list-table-pattern.md) |
| Fix a selector or decide whether to use `::deep` | [CSS isolation](references/css-isolation-fix-workflow.md) |
| Bind a child or restore focus | [Component binding](references/blazor-best-practices.md#1-bind-the-intended-state) · [Accessibility and focus](references/blazor-best-practices.md#4-keep-controls-accessible) |
| Cancel work or release JS references | [Async lifetime](references/blazor-best-practices.md#22-bound-async-work-to-the-component-lifetime) · [JS modules](references/blazor-best-practices.md#23-choose-a-js-module-owner) |
| Poll a visible page | [Auto-refresh](references/auto-refresh-page-pattern.md) |
| Persist Console preferences | [Browser storage](references/browser-storage-guide.md) |
| Select a reusable overlay, icon, content state, formatter or viewer | [Shared components](../monica-ui-components/SKILL.md) |

## Build a Console workbench

| Task | Read |
| --- | --- |
| Compose evidence, scroll regions, responsive behavior and page checks | [Workbench layout and state](references/monica-workbench-design-language.md) |
| Choose a visual hierarchy, data colors and type scale | [Visual language](references/monica-visual-language.md) |
| Use palette roles, preview scopes, fonts and scrollbars | [Theme CSS](references/theme-css-guide.md) |
| Match an individual theme | [Precision Default](references/monica-precision-design-language.md) or [Grove](references/monica-grove-design-language.md) |
| Diagnose first paint, theme switches and clipping | [Theme pitfalls](references/theme-authoring-pitfalls.md) |

## Maintain assets

| Task | Read |
| --- | --- |
| Extend `MoIcons` or import Lucide snapshots | [Icon authoring](references/moicon-authoring.md) |
| Ship local assets and licensed WOFF2 subsets | [Offline requirements](references/offline-requirements.md) |
| Locate the repository and run asset checks | [Repository tooling](references/repository-tooling.md) |
