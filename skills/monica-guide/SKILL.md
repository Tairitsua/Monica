---
name: monica-guide
description: Set up a Monica project, review skill and instruction changes, diagnose the launcher and local releases, or locate verified Framework source.
---

# Monica Guide

Use the `monica` launcher. `$monica-guide` names this skill. Start with [Monica Guide](https://monica.dpdns.org/guide) for a profile preview, or run `monica guide` to open the local editor. If the launcher is missing, use the [official download](https://monica.dpdns.org/downloads) or the distribution designated by the project. The launcher fetches signed releases on demand. A new product version does not require a new launcher.

## Choose the task

1. Use `monica guide workspaces --json` to list the channel, available releases and registered workspaces. For an explicit path, use `monica guide inspect --workspace <path> --json`. Opening Guide or exploring a profile does not configure a project.
2. For normal work in an existing project, follow the checked-out instructions and skills. Git supplies the exact versions in `.monica/guide.json`. A cold cache alone is no reason to run setup. Use the [local registration commands](references/cli.md#local-registration) to remember or forget a checkout. Reserve `remove` for an explicit request to remove project settings.
3. For setup, confirm the project, [profile and capabilities](references/profiles.md), products, versions and skill targets. Preview `monica guide setup --input <request.json> --json`. Review the affected paths and rules, then apply the same request with the approved plan digest. See [Preview and apply](references/cli.md#preview-and-apply) for an example. Keep project skills local unless the user explicitly requests a global installation.
4. Verify with `monica guide doctor --workspace <path> --json`. Review the diff and commit the pins, managed instructions and project skills together where the repository tracks them. See [source consistency](references/versioning.md#direct-source-references) for direct project references and [team upgrades](references/versioning.md#team-upgrades) for pin changes.

## Development routes

- Before guessing a source path, cloning, or using a moving branch, run `monica guide source resolve --repository monica --json`. Report missing bindings, changed commits and dirty checkouts. A lookup grants no write access.
- Before preparing an upstream issue, check `monica guide issue status --json` and follow [safety and discovery](references/safety.md) and `$monica-contribution`.
- For application work, load `$monica-application`, the repository-designated project specification and the matching building block template. Use `$monica-infra-execution` for operations and results, and `$monica-infra-coordination` for shared state. Route runtime failures to `$monica-troubleshooting`, extension and framework work to `$monica-framework`, and documentation to `$monica-docs-authoring`.
- See [toolbox intents](references/toolbox.md) for narrower tasks and [development boundaries](references/framework-development.md) when changing Guide. Publish bootstrap prompts only from [the bilingual manifest](assets/bootstrap-prompts.json).
