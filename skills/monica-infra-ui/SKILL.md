---
name: monica-infra-ui
description: Register and configure Monica Blazor UI hosting, the optional Shell, operational page access, themes, localization and home navigation. Diagnose Blazor static-asset 404s, empty stylesheets, inactive pages, and refresh 404s; use monica-ui-components for shared Blazor components and monica-infra-devops for independent DevOps workbenches.
---

# Monica Infrastructure UI

Use `Monica.UI.Host` for Blazor hosting and `Monica.UI.Console` for Console workbenches and their optional Shell. Add `Monica.Core.UI` only for kernel workbenches. The feature owners describe their diagnostics; this skill covers page admission, navigation, themes and localization.

## Host composition and shell

| Task | Read |
| --- | --- |
| Register Product pages, Console modules or generated application calls | [Application hosting](references/application-hosting.md) |
| Protect unsaved edits during navigation or connection loss | [Draft recovery](references/application-hosting.md#protect-unsaved-changes) |
| Load styles in a mixed host or own startup | [Document styles](references/application-hosting.md#register-document-styles) and [custom root](references/application-hosting.md#start-a-custom-document) |
| Enable the Shell or choose the home destination | [Shell and access](references/shell-and-access.md) |
| Choose a Console URL, link workbenches or choose a navigation category | [Workbench routes and categories](references/shell-and-access.md#name-and-link-console-workbenches) |
| Register module pages, routes and navigation items | [Page contributions](references/shell-and-access.md#contribute-module-navigation-and-routes) |
| Configure page permissions or check access to a destination | [Page access](references/shell-and-access.md#operational-page-access-and-error-boundaries) |
| Configure default themes, dark mode, bundled fonts, or host localization cultures | [Theme and localization](references/theme-and-localization.md) |
| Build a reusable, theme-aware Canvas 2D graph in a hosted page | [Canvas graph primitives](references/canvas-graphs.md) |

## Rendering and routing troubleshooting

| Task | Read |
| --- | --- |
| Diagnose Blazor script 404s, empty CSS, or visible but inactive controls | [Static assets](references/troubleshooting/static-assets.md) |
| Diagnose routes that work via navigation but return 404 on direct access or refresh | [Routing and refresh](references/troubleshooting/routing-and-refresh.md) |

For shared visual components, icons, Markdown, JSON, Diff, and time display, use `$monica-ui-components`. For Git, FileOps, Terminal, Kubernetes and Swagger workbenches, use `$monica-infra-devops`. For the system information page, use `$monica-infra-hosting` → `references/system-information.md`. For authoring components or translations, use `$monica-ui-development` and `$monica-ui-localization`.
