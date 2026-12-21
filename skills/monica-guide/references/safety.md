# Safety, discovery and offline behavior

## Project changes

- Project skills live under `.agents/skills` by default. Selecting Claude also projects to `.claude/skills`. Global projections change the user's skill directories and require an explicit request.
- Review all affected directories, especially existing skills with local changes. Review the [plan digest](cli.md#preview-and-apply) before applying. Guide stages complete skill trees under the workspace lock and attempts to restore the previous files if application fails. A `workspace.recovery` finding means restoration was incomplete. Inspect the files and backup locations before retrying. It does not merge individual files into a managed skill. Keep repository-specific skills outside managed trees.
- Check the exact marked spans in `AGENTS.md` and the Guide-owned `@AGENTS.md` import in `CLAUDE.md`. Preserve surrounding text. Repair duplicate or malformed markers before applying. Keep nested instruction files under their original owners.
- If instructions change, start a new agent run or session to load them. If skill discovery alone fails, inspect the target paths and restart the host only if necessary.
- A stale digest must be previewed again. After a failure inspect the project diff and run `doctor` before retrying. Do not replace a missing release with a branch, a partial archive or an unrelated channel.

## Local privacy

The site can suggest a profile. On the installed channel's HTTPS site, allow local access to use the verified local editor in the same tab. With HTTP, blocked browser access or a different site origin, choose **Open local Guide** or run `monica guide`. If a new release is missing from the local cache, run `monica products --refresh` while connected to that channel and retry.

Both modes keep project selection, review and approval on loopback. Keep the local session link private. Never paste it into chat, diagnostics or commits. Managed instructions direct the agent to look up source and issue preferences on the active device. Keep local paths and commits out of the shared project file. Do not commit cache entries, registry files, local request JSON or diagnostic logs.

Bindings are lookup locators. Read current identity, commit, path and dirty state each time. A binding cannot authorize a checkout mutation or a remote action.

## Offline operation

Warm the signed catalog, Guide engine, web assets and required versions while connected. Then set `MONICA_OFFLINE=1` to restrict release resolution to the local cache. Missing versions require a connection to the correct channel. Do not change project pins to work around a cache miss.

## Contribution policy

Read `monica guide issue status --json` before preparing an issue. `prepare` permits local drafts. `ask` requires asking first. `never` excludes preparation. Follow `$monica-contribution` for classification and the private route for suspected vulnerabilities. Remote actions require current-session approval. Change the mode only through a reviewed device preference or setup plan when requested.
