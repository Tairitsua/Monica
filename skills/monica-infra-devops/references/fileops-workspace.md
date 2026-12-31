# FileOps workspace and host policy

Reference `Monica.DevOps` for host filesystem access and `Monica.DevOps.UI` for the Console workbench. Create the allowed directories before registration. Supply `dataRoot` as an explicit host path.

```csharp
builder.AddMonica(monica =>
{
    monica.AddFileOps(options => options.RuntimeConfig = new()
    {
        AllowedRoots = [dataRoot],
        StartupPath = dataRoot
    });
    monica.AddFileOpsUI();
});
```

Call `app.UseMonica()` and `app.MapMonica()` in the web host. `AddUIShell()` is optional. The scoped `FileOpsFacade` checks the current caller's [permissions](../../monica-infra-web/references/access-control.md) independently of filesystem policy.

| Permission | Access |
| --- | --- |
| `FileOps.View` | `/files`, directory listings, file inspection and runtime policy reads |
| `FileOps.ManagePolicy` | `/files/policy` and policy writes. Editors also need View to load the policy. |
| `FileOps.Download` | Single-file downloads |
| `FileOps.Write` | Text saves, directory creation and uploads |
| `FileOps.Delete` | File and directory removals |

## Runtime policy is host-wide and in memory

An empty or entirely invalid `AllowedRoots` list falls back to the working directory, executable base directory and process temporary directory. An unavailable or out-of-scope startup path falls back to the first root. Normalization discards read-only paths outside the roots. Path checks follow OS-specific lexical rules. Symlinks and junctions can cross physical boundaries.

Preview normalized values before applying a policy. Applying replaces the policy for all sessions. A failed read after saving calls for a reload to confirm the effective values. Restart restores startup settings.

| Setting | Default | Constraint |
| --- | --- | --- |
| Writes and deletes | Both disabled | Independent switches |
| Hidden entries | Hidden | Includes dot-prefixed names and hidden attributes |
| Text size | 512 KiB | Minimum 4 KiB |
| Upload size | 20 MiB | Minimum 64 KiB |
| Per-file download size | 100 MiB | At least the normalized upload limit |
| Directory entries | 500 | 50 to 5,000 |

## Inspect and edit files

- Link directly to `/files/policy` to edit the policy. File and policy pages share drafts within a circuit. Applying a policy that invalidates an unsaved file requires confirmation for that file and draft revision. Absolute `path` and `file` query values can appear in browser history and request logs. The inspector rechecks policy on open.
- `BrowseAsync` returns a bounded list with `EntryLimit` and `IsTruncated`. There is no total count or paging. Search, counts and select-all use displayed rows. Changing filters can leave checked rows hidden. Review exact targets before a batch action.
- To create directories, upload files or save text, set `AllowWriteOperations = true` in `RuntimeConfig` and grant `FileOps.Write`. Use `ReadOnlyPaths` to exclude protected locations within the allowed roots. Deletion requires its own policy and permission.
- Preview uses bounded text detection. Saving requires a writable target and an allowed extension. Send an empty string to clear text. Missing or null content fails.
- Saving overwrites the file in place using the supplied encoding. Concurrent edits can be lost and an interrupted write can leave an empty or incomplete file. There is no version check, atomic replacement, backup or rollback. A failed reread can follow a successful write.

## Transfers and destructive results

- Uploading a same-name file replaces it. A copy failure or cancellation can leave partial content.
- Use `OpenDownloadAsync(path)` for one visible file within the download limit. Dispose the returned content stream after transfer. The Console buffers the file in the browser and confirms only that the download started. Checked rows are for batch deletion.
- Allowed roots cannot be deleted. Recursive deletion includes directory contents. `DeleteEntriesAsync` checks one policy snapshot, deduplicates targets in original order and stops on the first failure. Earlier deletions remain applied. Refresh the directory before retrying because failures omit a partial-success list.
