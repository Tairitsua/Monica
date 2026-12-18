# Git working-copy workspace

Grant `Git.View` for repository status and synchronization history. Manual synchronization requires `Git.Sync` and the manual trigger. Deleting a working copy requires `Git.Delete`. Credential inspection, resolver metadata and credential references require `Git.ManageCredentials`. All these checks run in the scoped `GitFacade`. The anonymous HTTP route `POST /git/webhooks/{provider}` authenticates requests through the configured provider's secret or signature checks.

The runtime registration ships in `Monica.DevOps`. A host that installs this workbench also references `Monica.DevOps.UI`.

Register `AddGit()` and `AddGitUI()` inside `builder.AddMonica(...)` to expose `/git-repositories`, `/git-repositories/history`, and `/git-credentials`. `AddGit()` brings EventBus and HostedService. `AddGitUI()` brings Localization and Console. Add `AddUIShell()` for the optional shell. The host controls access to each route (`$monica-infra-ui`, `references/shell-and-access.md`).

Use `MoQuerySearch` for the Git search draft and `q` for the applied text. Opening repository evidence retains the current filters. For example, a host mounted at `/lab/` can open `/lab/git-repositories?sort=size&repo=alpha`. Closing the evidence sheet should retain `sort=size`. On the history page, `repo` filters the list and `inspectRepo` selects evidence independently.

The repository and history documents load the activity module for keyboard navigation on the timeline and hourly strip. Opening Credentials alone does not load those charts.

## Register repositories and sync triggers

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

- **Disposable paths only:** point `localPath` at a dedicated disposable working copy, never an ordinary development checkout.
- **Sync triggers:** default triggers include `Startup`, `Webhook`, and `Manual`; `UseSyncTriggers(...)` replaces the set. Disabling `Manual` sync does not disable local directory deletion.

## Operational semantics and destructive actions

- **Synchronize is destructive:** fetching/cloning forces checkout of the target branch, hard-resets to the remote tip, and deletes untracked files.
- **Delete local:** removes the entire local directory including Git data and local-only files while keeping the registration and remote; re-cloning cannot recover discarded local-only files.
- **Ready vs clean:** `Ready` is a runtime status, not proof of a clean worktree, remote connectivity, or valid credentials. Missing last-sync timestamps mean no successful sync in the current host process.
- **In-memory history:** `GitFacade.GetSyncHistoryAsync()` retains active operations plus up to 200 completed operations host-wide (25 per repository) in process memory until restart.

The Console workbench reserves one command while a confirmation is open. Cancel is focused initially. Escape or Cancel releases the reservation without starting a command. Accepting a captured operation starts it once, even if another click arrives before the response.

## Credentials and redaction

- `/git-credentials` and `GitFacade.GetRepositoryReferencesAsync()` expose registered credential metadata (ID, auth kind, username, token/password presence) and resolver precedence (descending `Order`, then case-insensitive resolver ID; first non-null resolver wins).
- Presence is not proof of valid authentication. Built-in redaction strips configured token/password literals and common URL secrets from retained operation errors, but is not an arbitrary-secret scanner—keep credentials out of UI payloads and screenshots.

## Inbound webhooks

Register a singleton webhook provider inside `AddMonica` to map `POST /git/webhooks/{provider}`. Each provider registration requires an ASP.NET Core host. `AddGit()` alone leaves the route unmapped.

- **Built-in push handlers:** `UseGitHubWebhookProvider(options => options.Secret = ...)`, `UseGitLabWebhookProvider(options => options.Token = ...)`. Routes use the finalized option `RouteSegment` (defaults: `github`, `gitlab`).
- Register derived handlers with `UseGitHubWebhookProvider<TProvider>(configure)` or `UseGitLabWebhookProvider<TProvider>(configure)`. Pass `IOptions<ModuleGitOption>` and `ILogger<TProvider>` to the corresponding GitHub or GitLab base. It authenticates requests and logs malformed JSON.
- The general `GitWebhookProviderBase` has a parameterless constructor. Inject `ILogger<TProvider>` only if your custom provider logs.
- **Explicit routes:** `AddWebhookProvider<TProvider>("route")` for any `IGitWebhookProvider`. Routes are case-insensitive, nonempty, ASCII letters/digits/`.`/`_`/`-` only, excluding `.` and `..`. Same-type repeats are idempotent; different types conflict.

Registering any GitHub/GitLab base-family provider requires its non-blank credential, even via an explicit route. GitLab tokens allow printable US-ASCII (0x20–0x7E), including internal spaces but no leading/trailing whitespace. These shared credentials protect the provider, not individual repositories; sync targets only host-registered repositories. Option diagnostics redact both. Other providers own authentication without built-in credentials.

Unknown routes return `404` without reading the body. GitHub checks the single signature header, reads bounded raw bytes and verifies HMAC, then inspects the event and JSON. GitLab checks the single token header, then the event, then reads bounded bytes and parses JSON. Authentication failures return generic `401`; oversized bodies return generic `413` (`MaxWebhookPayloadBytes`, default 1 MiB); invalid authenticated event headers, UTF-8, or JSON return `400`. Ignored events or disabled `Webhook` synchronization return `202` without lookup. Authenticated sync requests return `404` for unmatched repositories, `202` for successful sync, or `500` for failed sync.

Breaking changes: `IGitWebhookProvider.RouteSegment` is removed; unkeyed DI registrations are rejected during composition (ignored if added later). Override the authenticated handlers, not the sealed processing methods; their `JsonElement` replaces `JsonDocument` and expires when the handler task completes. Construct `GitWebhookProcessResult` via `Accepted`, `Rejected`, or `SyncRequested`.
