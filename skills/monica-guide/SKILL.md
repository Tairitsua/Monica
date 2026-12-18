---
name: monica-guide
description: Locate and use Monica Guide for workspace setup, skill installation, diagnostics, updates, source lookup and routing to Monica development skills.
---

# Monica Guide

Use the standalone `Monica.Guide` executable for installation and workspace state. Read [toolbox intents](references/toolbox.md) when the user has not chosen a workspace or development path.

## Locate the engine

1. Read `executablePath` from `installation.json` under `MONICA_GUIDE_DATA_ROOT` or the platform default. Windows uses `%LOCALAPPDATA%\Monica.Guide`, Linux uses `~/.local/share/Monica.Guide` and macOS uses `~/Library/Application Support/Monica.Guide`. In the examples `$monica-guide` denotes this executable.
2. In an authorized standalone Guide checkout, use `dotnet run --project Monica.Guide.App --framework net10.0 -- <command> …`.
3. If needed, obtain the [complete client](https://monica.dpdns.org/downloads) with its bundled Framework skills. Initial setup works offline.

## Choose the task

| Intent | First action |
| --- | --- |
| Explore the installation | `$monica-guide overview --json` and `$monica-guide workspaces --json` |
| Diagnose installation or projection drift | [`status` or `doctor`](references/cli.md#read-only-commands), optionally with `--workspace <path>` |
| Initialize a repository | Confirm its [profile and capabilities](references/profiles.md) before previewing `init --workspace <path> --profile <profile>` |
| Install, refresh or remove skills | Review the [mutating commands](references/cli.md#mutating-commands) and [discovery and offline rules](references/safety.md) |
| Update a release | Check [versions and skill revisions](references/versioning.md) and verify checksums before activation |
| Inspect framework source | `$monica-guide source resolve --repository monica --json`. Report dirty or moved checkout warnings. The location grants lookup only. |
| Work on the Guide engine | [Framework and engine ownership](references/framework-development.md) |

Install skills into the confirmed workspace by default. Global installation needs an explicit request. The optional `GlobalGuideSkill` preference keeps the Guide skill global across workspace updates. Each product has one active release. Use the [canonical bootstrap prompts](assets/bootstrap-prompts.json).

For workspace and installation changes, review the preview and apply only the unchanged approved digest. For an initialized workspace, use the following sequence.

```bash
$monica-guide configure --workspace <path> --json
$monica-guide configure --workspace <path> --apply --plan-digest <digest>
```

## Development routes

- Applications use `$monica-application` and the project spec, then the relevant template. Use `$monica-infra-execution` for calls and `$monica-infra-coordination` for shared resources.
- Framework and extension work starts with `$monica-framework`. Use `$monica-docs-authoring` for guidance and `$monica-troubleshooting` for runtime failures.
- Before preparing an upstream issue, check `issue status` and follow `$monica-contribution`. Honor the reporting mode. Remote actions require current-session approval.
