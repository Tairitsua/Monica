# FileOps workspace and host policy

Reference `Monica.DevOps` for host filesystem access and `Monica.DevOps.UI` for the Console workbench. Create the allowed directories before registration. Supply `dataRoot` and `readOnlyDirectory` as explicit host paths.

```csharp
builder.AddMonica(monica =>
{
    monica.AddFileOps(options => options.RuntimeConfig = new()
    {
        AllowedRoots = [dataRoot],
        StartupPath = dataRoot,
        ReadOnlyPaths = [readOnlyDirectory],
        AllowWriteOperations = true,
        AllowDeleteOperations = false
    });
    monica.AddFileOpsUI();
});
```

Call `app.UseMonica()` and `app.MapMonica()` in the web host. `AddUIShell()` is optional. The scoped `FileOpsFacade` checks the current caller's [permissions](../../monica-infra-web/references/access-control.md) independently of filesystem policy.

| Permission | Access |
| --- | --- |
| `FileOps.View` | `/ui/file-ops`, directory listings, file inspection and runtime policy reads |
| `FileOps.ManagePolicy` | `/ui/file-ops/policy` and policy writes. Editors also need View to load the policy. |
| `FileOps.Download` | File and ZIP transfers |
| `FileOps.Write` | Text saves, directory creation and uploads |
| `FileOps.Delete` | File and directory removals |

## Runtime policy is host-wide and in memory

An empty or entirely invalid `AllowedRoots` list falls back to the working directory, executable base directory and process temporary directory. An unavailable or out-of-scope startup path falls back to the first root. Normalization discards read-only paths outside the roots. Path checks follow OS-specific lexical rules. Symlinks and junctions can cross physical boundaries.

Preview normalized values before applying a policy. Applying replaces the policy for all sessions. A failed read after saving calls for a reload to confirm the effective values. Restart restores startup settings.

| Setting | Default | Constraint |
| --- | --- | --- |
| Writes and deletes | Writes enabled, deletes disabled | Independent switches |
| Hidden entries | Hidden | Includes dot-prefixed names and hidden attributes |
| Text size | 512 KiB | Minimum 4 KiB |
| Upload size | 20 MiB | Minimum 64 KiB |
| Per-file download size | 100 MiB | At least the normalized upload limit |
| Directory entries | 500 | 50 to 5,000 |

## Inspect and edit files

- File and policy pages share drafts within a circuit. Applying a policy that invalidates an unsaved file requires confirmation for that file and draft revision. Absolute `path` and `file` query values can appear in browser history and request logs. The inspector rechecks policy on open.
- `BrowseAsync` returns a bounded list with `EntryLimit` and `IsTruncated`. There is no total count or paging. Search, counts and select-all use displayed rows. Changing filters can leave checked rows hidden. Review exact targets before a batch action.
- Preview uses bounded text detection. Saving also requires a writable target and an allowed extension. Send an empty string to clear text. Missing or null content fails. Saving replaces the full text using the supplied encoding without a version check, atomic replacement, backup or rollback. A failed reread can follow a successful write.

## Transfers and destructive results

- Uploading a same-name file replaces it. A copy failure or cancellation can leave partial content.
- Callers own download streams. ZIP downloads include visible descendants, preserve empty directories and distinguish duplicate archive names. Closing the stream removes the temporary archive. Browser confirmation indicates transfer initiation only.
- Allowed roots cannot be deleted. Recursive deletion includes directory contents. `DeleteEntriesAsync` checks one policy snapshot, deduplicates targets in original order and stops on the first failure. Earlier deletions remain applied. Refresh the directory before retrying because failures omit a partial-success list.
