# Monica UI Console

This Razor class library supplies the Console document, workbench controls, themes and optional navigation. Each feature declares its pages, assets and access requirements. `AddUIShell()` adds navigation to the Console.

- [Application hosting](../../../skills/monica-infra-ui/references/application-hosting.md) covers standalone applications and mixed Product and Console hosts.
- [Shell and page access](../../../skills/monica-infra-ui/references/shell-and-access.md) explains navigation, focus mode and admission.
- [UI components](../../../skills/monica-ui-components/SKILL.md) describes reusable workbench controls.

The browser loads the local D3 module for graph views. Markdown and its lazy Mermaid renderer live in `Monica.UI.Content`. See the [UI asset build](../../../scripts/ui-assets/README.md) to regenerate third-party modules and notices.
