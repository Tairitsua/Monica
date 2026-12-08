# Git working-copy workspace

The runtime registration ships in `Monica.DevOps`. A host that installs this workbench also references `Monica.DevOps.UI`.

Register `AddGit()` and `AddGitUI()` inside `builder.AddMonica(...)` to expose `/git-repositories`, `/git-repositories/history`, and `/git-credentials`. `AddGit()` brings EventBus and HostedService; `AddGitUI()` brings Localization and Shell UI and enforces the host's operational access policy (`$monica-infra-ui`, `references/shell-and-access.md`).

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

## Credentials and redaction

- `/git-credentials` and `GitFacade.GetRepositoryReferencesAsync()` expose registered credential metadata (ID, auth kind, username, token/password presence) and resolver precedence (descending `Order`, then case-insensitive resolver ID; first non-null resolver wins).
- Presence is not proof of valid authentication. Built-in redaction strips configured token/password literals and common URL secrets from retained operation errors, but is not an arbitrary-secret scanner—keep credentials out of UI payloads and screenshots.

## Inbound webhooks

`POST /git/webhooks/{provider}` hands each request to the registered provider whose `RouteSegment` matches. The route is optional: set the module's `EnableMinimalApi` or the host's `EnableMinimalApiByDefault`, and keep the `Webhook` sync trigger enabled for requests to be processed.

- **Built-in providers:** `UseGitHubWebhookProvider(options => options.Secret = ...)` and `UseGitLabWebhookProvider(options => options.Token = ...)` handle push events. Each secret is required: `AddMonica` fails composition while it is blank. GitHub verifies the `X-Hub-Signature-256` HMAC of the raw body and GitLab compares the `X-Gitlab-Token` header in constant time; a request that fails validation returns `401`.
- **Derived providers:** a provider derived from `GitHubWebhookProviderBase` or `GitLabWebhookProviderBase` authenticates with the same secret and returns `401` for every request while it is blank.
- **Custom providers:** `AddWebhookProvider<TProvider>()` registers a provider that implements `IGitWebhookProvider` and owns its own request authentication.

An authenticated push that matches a registered repository synchronizes it with the `Webhook` trigger; one with no matching repository returns `404`.
