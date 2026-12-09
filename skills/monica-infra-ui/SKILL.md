---
name: monica-infra-ui
description: Register and configure Monica Blazor UI hosting, the optional Shell, operational page access, themes, localization, and module diagnostics. Diagnose Blazor static-asset 404s, empty stylesheets, inactive pages, and refresh 404s; use monica-ui-components for shared Blazor components and monica-infra-devops for independent DevOps workbenches.
---

# Monica Infrastructure UI

Compose Blazor UI hosting, shell access control, theming, and localization, or diagnose static-asset and routing failures.

## Host composition and shell

| Task | Read |
| --- | --- |
| Choose UI foundation vs Shell, map Blazor providers, or register page assemblies | [Application hosting](references/application-hosting.md) |
| Enable the Shell, configure operational page access, register module navigation, or open Module System diagnostics | [Shell and access](references/shell-and-access.md) |
| Configure default themes, dark mode, bundled fonts, or host localization cultures | [Theme and localization](references/theme-and-localization.md) |
| Build a reusable, theme-aware Canvas 2D graph in a hosted page | [Canvas graph primitives](references/canvas-graphs.md) |

## Rendering and routing troubleshooting

| Task | Read |
| --- | --- |
| Diagnose Blazor script 404s, empty CSS, or visible but inactive controls | [Static assets](references/troubleshooting/static-assets.md) |
| Diagnose routes that work via navigation but return 404 on direct access or refresh | [Routing and refresh](references/troubleshooting/routing-and-refresh.md) |

For shared visual components, icons, Markdown, JSON, Diff, and time display, use `$monica-ui-components`. For Git, FileOps, Terminal, K8S, Utilities, System Info, and Swagger workbenches, use `$monica-infra-devops`. For authoring components or translations, use `$monica-ui-development` and `$monica-ui-localization`.
