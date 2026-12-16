---
name: monica-ui-components
description: Reuse Monica shared Blazor UI components, visual instruments, modal evidence side sheets, context menus, icons, Markdown and Mermaid viewers, JSON and Diff viewers, diagnostic text, content states, and page time formatting. Use when building business or framework Blazor pages; use monica-infra-ui for host composition and shell access.
---

# Monica shared UI components

Select an existing `Monica.UI.Primitives`, `Monica.UI.Console` or `Monica.UI.Content` component by semantic meaning before writing page-local markup.

## Visual instruments, layout, and feedback

| Task | Read |
| --- | --- |
| Own native dialog, popover, tab and combobox behavior without a Console theme | [Interaction primitives](references/primitives.md) |
| Reuse findings, fact grids, filter chips, meters, side sheets (`MoSideSheet`), or cursor menus (`MoContextMenu`) | [Visual components](references/visual-components.md) |
| Render `MoIcons` SVGs or bind icons to MudBlazor control slots | [Icons](references/icons.md) |
| Center loading or empty content regions (`MoContentState`) | [Content states](references/content-states.md) |
| Format page timestamps and deployment timezones (`MoTimeFormatter`) | [Page time display](references/time-display.md) |

## Content viewers, editors, and diagnostics

| Task | Read |
| --- | --- |
| Render `MoMarkdown`, interactive Mermaid diagrams, or host `/markdown-docs` | [Markdown](references/markdown.md) |
| Build multi-view Mermaid tabs with synchronized explanations and legends | [Mermaid views](references/mermaid-views.md) |
| View or edit structured JSON (`MoJson`) | [JSON](references/json.md) |
| Compare text or embed a Diff viewer | [Text comparison](references/diff.md) |
| Embed a module option diagnostics panel | [Option diagnostics](references/stack-trace.md#display-module-option-diagnostics) |
| Display and copy captured exceptions or diagnostic text | [Diagnostic text](references/stack-trace.md) |

For host UI setup, shell access, and theming, use `$monica-infra-ui`. For Blazor component authoring mechanics and design language, use `$monica-ui-development`; for translations, use `$monica-ui-localization`.
