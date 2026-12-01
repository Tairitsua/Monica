# Git working-copy workspace

`AddGitUI()` contributes `/git-repositories`, `/git-repositories/history`, and `/git-credentials`
to Infrastructure. The views cover working-copy posture, retained sync and deletion activity,
and credential registrations with resolver precedence. They share a circuit-scoped snapshot,
a route rail, and right-side evidence sheets. All routes follow the host's existing shell access policy. The UI module requires Git,
Localization, and Shell UI; it does not add a separate authentication scheme.

```csharp
builder.AddMonica(monica =>
{
    monica.AddGit()
        .UseSyncTriggers(GitSyncTrigger.Manual)
        .AddRepository(
            id: "handbook",
            remoteUrl: builder.Configuration["Git:HandbookRemote"]
                ?? throw new InvalidOperationException("Git:HandbookRemote is required."),
            localPath: Path.Combine(builder.Environment.ContentRootPath,
                "managed-working-copies", "handbook"),
            branch: "main");
    monica.AddGitUI();
});
```

The registration methods are in `Monica.Modules`; `GitSyncTrigger` is in
`Monica.DevOps.Git.Models`. Use a dedicated disposable working-copy directory. Synchronization
and deletion can discard local-only content, so do not point maintenance actions at an ordinary
development checkout. The underlying module requires EventBus and HostedService through its
descriptor. `UseSyncTriggers` replaces the enabled set; the example selects Manual only. The
module's default set includes Startup, Webhook, and Manual. The facade and service enforce the
configured Manual policy; disabling it does not disable the independent delete-local action.

The repository inventory combines `states`, `q`, `dirty=1`, and `credential` filters. `sort`
orders the visible working copies and `window` selects the timeline range. These controls
leave the exact selected target and Sync all scope intact. Refresh reads disk and runtime
evidence. A failed read retains the previous accepted snapshot and its observation time.
`repo`, `event`, and `inspectCred` select evidence. The repository sheet shows the configured
and resolved branch and path, full commit, directory size, redacted messages and five recent
retained operations.

Ready is a runtime state, not proof of a clean worktree, remote connectivity, or successful
authentication. Local availability describes disk evidence; during an operation it can mean
directory existence. Local changes are independent of Ready. Last successful sync is distinct
from snapshot receipt time and remains recorded after local deletion. A missing timestamp means
no successful sync is recorded in the current host runtime. Progress percentages describe the active stage. A `NotReady` working copy with a last error
contributes to the sync or clone failure count while retaining its actual state in the inventory.

Synchronize fetches or clones, forcibly checks out the target branch, hard-resets to the remote
tip, and removes untracked files. Its confirmation identifies the target and loss effect. Sync
all applies to the complete configured set and can return mixed successes and failures. Delete
local removes the resolved directory and its contents, including Git data and local-only files;
the registration and remote remain. Re-cloning cannot recover discarded local-only content.
Cancel, Escape, dismissal, or retiring a pending confirmation does not admit a mutation. Leaving
after an affirmative action stops UI publication and tracking while joining the actual operation;
the current facade does not offer page-lifetime cancellation of an admitted backend mutation.

The history ledger combines `q`, `repo`, `trigger`, `outcome`, and `hour`. Hour keys encode the
start of a deployment clock hour as UTC epoch milliseconds. `event` opens an exact operation and
`inspectRepo` selects a working copy independent of the repository filter. `GitFacade.GetSyncHistoryAsync()`
returns active operations and up to 200 completed operations across the serving host, with a
limit of 25 completed operations per repository. Capture starts with each host process and stays
in memory until restart. The snapshot exposes its observation time and eviction boundary. Each
record carries the actual trigger, outcome, commit transition, duration and failed stage when
available. The replacement flag means a completed sync replaced a dirty worktree. Partial
changes remain possible when a destructive stage fails. Inspect a failed working copy to verify
its current state. A disabled trigger or canceled confirmation creates no operation record.

`/git-credentials?credential=<escaped-id>` focuses an exact case-insensitive registration or an
unregistered reference. `q` and `type` filter registrations, and `inspectCred` opens metadata evidence.
`GitFacade.GetRepositoryReferencesAsync()` reads configured links, cached state and redacted errors
without opening worktrees or resolving credentials. A repository chip explicitly requests that
individual working copy. Failure to read metadata or references leaves prior evidence visible
with a degraded state and suspends missing-reference judgments whose inputs are unavailable.
Custom `IGitRepositoryService` implementations can expose both reads through the corresponding
interface methods. Their default implementations report the capability as unsupported.

Credential metadata contains ID, authentication kind, user name, and registered token/password
presence. Presence is not an authentication result or a claim about externally supplied secrets.
Resolvers are listed in descending Order, then case-insensitive Resolver ID order; the first
resolver returning a credential wins. The ledger does not claim which resolver ran for a
particular reference. Implementation type names are namespace-qualified display names with
readable generic arguments, not serialized CLR identities.

UI text redacts configured token/password literals and common URL credential fields before
presentation. That bounded hygiene is not an arbitrary-secret detector. Keep credentials and
complete module options out of UI payloads, copied evidence, and screenshots. Routed components own their interop, targeted evidence reads and pending confirmations. The
circuit owns the shared Git controller. The default service redacts configured and resolved
credential values and common URL secret fields before retaining operation errors.
Component authoring and responsive review follow the
working-interface language in `$monica-ui-development` (`references/monica-workbench-design-language.md`).
