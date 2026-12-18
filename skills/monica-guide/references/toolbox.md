# Toolbox intents

| Goal | Start here |
| --- | --- |
| Learn what is available | Run `monica guide workspaces --json` without selecting a workspace. |
| Preview a new project | Open the [Guide page](https://monica.dpdns.org/guide), choose a profile and connect the local launcher. |
| Register a checked-out project | Inspect it by absolute path, review the returned selection and run a [setup preview](cli.md) with those pins. Ordinary command execution needs no editor registration. |
| Update one product | Compare `monica products --refresh` with `inspect`. Change the selected version only, then review the complete project plan. |
| Prepare for offline use | Run `monica ensure framework --workspace .` for the pinned Framework payload. Open Guide once to cache its web assets. See [versioning](versioning.md). |
| Diagnose a project | Run `monica guide doctor --workspace . --json`. For failures inside a running application, use `$monica-troubleshooting`. |
| Locate Framework code | Run `monica guide source resolve --repository monica --json` before considering a new binding. |
| Draft an upstream report | Read `monica guide issue status --json` and use `$monica-contribution`. |

## Source lookup

A binding records one local checkout of the canonical repository. Read the stored and observed commits, exact ref, provenance and path health. Return the path with any dirty or moved warning when it is still usable. If exact parity is required, verify the observed commit first. A missing or invalid binding calls for a user-supplied canonical checkout. Do not automatically clone, fetch or select a default branch.

## Repository selection

An informational request can start in any directory. Confirm a target only when the user wants a project change. Detection is advisory. Keep each project in its own directory, including separate Git worktrees. Selecting a path for one operation leaves all other projects on their own versions.
