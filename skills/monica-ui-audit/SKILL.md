---
name: monica-ui-audit
description: Audit Monica Blazor UI for async disposal, JS interop ownership, native control semantics, URL state, responsive containment, theme roles, prototype fidelity and user-visible type formatting. Use for requested reviews or a concrete UI risk.
---

# Monica UI Audit

Start with the named route or component. Trace its Razor markup, code-behind, isolated CSS, state owner, DI lifetime and JavaScript as far as the failure reaches. For a repository-wide audit, follow timers, subscriptions, background work and disposal through their production owners.

| Finding | Read |
| --- | --- |
| P0 resource lifetime or P1 keyboard, focus, overlays, drafts and URL state | [Lifetime and interaction](references/audit-categories.md) |
| P2 sizing, containment, breakpoints or scroll ownership | [Layout and scrolling](references/layout-and-scrolling.md) |
| P3 visual evidence, P4 theme coupling or P5 display formatting | [Theme and display](references/theme-and-display.md) |

Identify the document and layout before applying appearance checks. See `$monica-infra-ui` → `references/application-hosting.md#product-and-workbench-documents`. Product uses the application's visual system and layout. Console uses its public palette and shared controls. Apply [workbench composition](../monica-ui-development/references/monica-workbench-design-language.md) when the page has an operational workbench task. When an otherwise rendered page is inert or styled incorrectly, verify its declared asset URLs and responses at the deployed base path using `$monica-infra-ui` → `references/troubleshooting/static-assets.md`.

Keep reviews read-only unless fixes were requested. Prioritize reproducible effects and cite the file, line, relevant state, observed behavior and impact. Use a repeatable interleaving for lifetime findings and the live DOM, computed styles or screenshots for browser findings. Include the relevant build or browser evidence in a requested repair.
