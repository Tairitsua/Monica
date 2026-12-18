# CLI and project state

Run `monica --help` and `monica guide --help` for the installed command surfaces. The Windows download requires .NET 10. Install the .NET 10 SDK or ASP.NET Core runtime to run Guide. `monica install` copies the launcher to the user's bin directory and on Windows registers PATH and the `monica://` handler. Then open a new terminal. On other platforms add the reported directory to PATH and use `monica guide`.

## Read a workspace

```bash
monica products
monica guide workspaces --json
monica guide inspect --workspace . --json
monica guide doctor --workspace . --json
```

`products --refresh` checks the signed channel catalog. `inspect` reads an existing project's `setup` object or suggests a profile. A missing or incompatible pin requires investigation. `doctor` checks local availability, release integrity and workspace health. `monica ensure framework --workspace . --json` can fetch a declared Framework release without changing project files.

## Preview and apply

For an existing project, start with the entire `setup` object from `inspect`. Preserve all selected products, targets, capabilities and disabled rules. Omitting a product requests its removal. Edit only the requested choices.

For a new project substitute the absolute path and confirmed profile in this example. An omitted product version selects the channel offer for a new product and retains an existing pin. Supply an exact version without a leading `v` when installing from a specific Framework release.

```json
{
  "workspace": "/absolute/path/to/project",
  "modules": ["Tairitsua.Monica"],
  "profile": "application",
  "capabilities": [],
  "claude": false,
  "manageInstructions": true,
  "disabledRules": { "Tairitsua.Monica": [] },
  "versions": { "Tairitsua.Monica": "1.2.3" }
}
```

Use a temporary request file outside the repository or pass JSON on standard input with `--input -`. Treat `1.2.3` as an example. Verify the intended release exists in the selected channel.

```bash
monica guide instructions --input request.json --json
monica guide setup --input request.json --json
monica guide setup --input request.json --apply --plan-digest <approved-digest> --json
monica guide doctor --workspace . --json
```

`instructions` shows effective rules, skill names and managed text. The setup preview may fill the local cache. It leaves the project unchanged. Inspect `checks`, `plan.actions` and `plan.planDigest`. Apply recalculates the plan under the mutation lock. Verify `plan.applied`. A changed digest requires a fresh review. A deliberate downgrade may require `"allowDowngrade": true` in the reviewed request.

`setup` can also accept `"instructions": {"issueMode": "ask"}` to change the shared policy. Keep that field absent unless a policy change was requested. `monica guide forget --workspace <path>` previews removal of managed workspace files and the local registration. Inspect its exact targets before applying.

## Source and global preferences

| Command after `monica guide` | Purpose |
| --- | --- |
| `source list` | Inspect shared bindings. |
| `source resolve --repository monica` | Observe the canonical checkout, provenance, stored and observed commits, path and warnings. |
| `source bind --repository monica --source-path <checkout>` | Preview a binding. Optionally require `--source-ref <tag-or-commit>`. |
| `source unbind --repository monica` | Preview removal of the binding. |
| `issue status` | Read the shared preparation policy. |
| `configure --environment windows --target shared` | Preview a global Framework projection only when explicitly requested. |
| `unconfigure --environment windows --target shared` | Preview removal from that global target. |

Add `--json` for machine output. Workspace, source binding and global skill changes use the same `--apply --plan-digest <digest>` approval pair. Project commands return 0 on success including warnings, 2 on usage or operational failure and 3 on blockers. Source and global reports may also return 1 for a warning. Read the diagnostics even on success.

## Portable and local data

`.monica/guide.json` uses schema 3. Each `products[id]` holds the exact `version`, `profile`, `capabilities` and `disabledRules`. Shared fields include `skillTargets`, `manageInstructions` and `managedClaudeImport`. Keep machine paths, timestamps and cache state out of this file.

`MONICA_HOME` defaults to `~/.monica`. Channel-specific Guide state under `guide/<channel>` contains the local registry, ownership ledger, source bindings and issue preference. `MONICA_GUIDE_DATA_ROOT` overrides that state directory. The local registry helps the editor find projects. It never overrides a Git pin.
