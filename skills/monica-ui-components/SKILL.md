---
name: monica-ui-components
description: Choose and use Monica Blazor components for headless interactions, Console dialogs, tabs, side sheets, context menus, visual instruments, icons, loading states, time display, Markdown, Mermaid, JSON, Diff and diagnostics. Use monica-infra-ui for host composition and shell access.
---

# Monica shared UI components

Use native HTML for simple controls. Choose the smallest package that supplies the missing behavior. Shell is optional for all three.

| Task | Package and reference |
| --- | --- |
| Keep your own markup and styles for a modal, popover, tab list or combobox | `Monica.UI.Primitives` · [Interaction ownership](references/primitives.md#keep-ownership-local) |
| Render `MoMarkdown` and diagrams | `Monica.UI.Content` · [Assets and rendering](references/markdown.md) |
| Synchronize Mermaid tabs, legends and explanations | `Monica.UI.Content` · [Named views](references/mermaid-views.md) |

Publishing a document library at `/markdown-docs` also requires [catalog and page registration](references/markdown.md#register-document-libraries-and-markdown-ui).

## Console components

`Monica.UI.Console` supplies the following controls. Reference `Monica.UI.Content` separately when you need Markdown.

| Task | Read |
| --- | --- |
| Show findings, facts, meters or navigation | [Visual instruments](references/visual-components.md#select-a-component) |
| Search, filter or page through a register | [Query controls](references/visual-components.md#filter-and-page-results) |
| Edit, confirm, search commands or notify | [Dialogs and announcements](references/visual-components.md#console-dialogs-and-announcements) |
| Inspect evidence or switch panels | [Side sheets](references/visual-components.md#modal-evidence-side-sheets) · [Tabs](references/visual-components.md#tabs) |
| Open a menu on an item | [Cursor menus](references/visual-components.md#shared-cursor-menus) |
| Draw icons or show loading and empty regions | [Icons](references/icons.md) · [Content states](references/content-states.md) |
| Format page timestamps in the configured zone | [Time display](references/time-display.md) |
| View or edit JSON, or compare text | [JSON](references/json.md) · [Diff registration](references/diff.md) |
| Display captured options or exception text | [Option diagnostics](references/stack-trace.md#display-module-option-diagnostics) · [Stack trace registration](references/stack-trace.md) |

For host composition use `$monica-infra-ui`, for component authoring `$monica-ui-development` and for translations `$monica-ui-localization`.
