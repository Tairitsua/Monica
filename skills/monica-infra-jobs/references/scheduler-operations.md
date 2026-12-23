# Operate scheduled work

Register [JobScheduler](scheduler.md) with a store and scope. Check each facade result's status and `Data`.

## Operator permissions

Resolve `JobSchedulerFacade` in the caller's scope. It checks each operation against the current principal. Host rules for the `JobSchedulerPermissions.Group` group default to denial. The typed enqueue API, scheduler store and workers remain independent of operator permissions.

| Permission on `JobSchedulerPermissions` | Operation | Resource |
| --- | --- | --- |
| `View` | Read definitions, execution summaries, runtime, analytics and maintenance previews | None |
| `ViewSensitive` | Read arguments and raw retained history through `GetExecutionSensitiveDetailAsync` | Stored job |
| `Trigger` | Trigger or run now | Requested job |
| `Cancel` | Cancel an execution or include queued cancellations in removal | Stored job or each removal target |
| `UpdatePolicy` | Replace, pause or resume a policy | Each requested job |
| `RemoveDefinition` | Remove reviewed definitions atomically | Each requested job |
| `RetireOwner` | Permanently retire a workload owner | Owner with a null job key |

Permissions are independent. Constrain a trigger by matching the configured scheduler scope and exact owner key.

```csharp
auth.For(JobSchedulerPermissions.Trigger).RequireAuthenticated()
    .AddResourceRequirement<JobAuthorizationResource>(
        new Microsoft.AspNetCore.Authorization.Infrastructure.AssertionRequirement(context =>
            context.Resource is JobAuthorizationResource { SchedulerScopeKey: "orders-prod", OwnerKey: "reports" }));
```

Cancellation and sensitive reads resolve identity from the stored instance. When a resource is required, an unknown instance returns Forbidden. Otherwise a permission check precedes lookup. Handle Unauthorized and Forbidden as operation outcomes. See $monica-infra-web → `references/access-control.md`.

**Opaque identities:** treat `OwnerKey`, `JobKey`, and `InstanceId` as exact, case-sensitive opaque strings. Never trim, normalize, or substitute substring search when an exact identity is required.

## Enqueue, trigger, and cancel

In application code, enqueue local typed triggered jobs through `IJobManager`:

```csharp
var instanceId = await triggeredJobs.EnqueueAsync<JobRefreshOrder, RefreshOrderArgs>(
    new RefreshOrderArgs { OrderId = 42 },
    delay: TimeSpan.FromMinutes(5),
    cancellationToken: cancellationToken);
```

For immediate idempotent submission supply `instanceId` and omit `delay`. Use the same job and payload on replay. Delayed idempotent submissions require an absolute `AvailableAtUtc` on the store. The delay sets the earliest eligible time. Omitting it makes the execution eligible immediately. The enqueue token controls admission. To cancel after admission, pass the returned ID to `await triggeredJobs.CancelExecutionAsync(instanceId, cancellationToken)`. A running attempt must cooperate with cancellation.

For operator commands through `JobSchedulerFacade`:
- `TriggerAsync(new JobTriggerRequest { OwnerKey, JobKey, JobArgs })` queues a present, enabled triggered definition; `JobArgs` JSON must match its declared argument contract.
- `RunRecurringNowAsync(new JobRecurringRunNowRequest { OwnerKey, JobKey })` queues an immediate execution for a present recurring definition without advancing its schedule cursor, even while automatic scheduling is paused.
- For idempotent retries, reuse `InstanceId`, method, owner, job key and exact serialized arguments while the execution is retained.
- On `TriggerAsync` replay, omit `AvailableAtUtc` or repeat the original instant. A later claim time after retry, release or recovery conflicts. Without a recorded initial instant, only omission works.
- `CancelExecutionAsync(instanceId, reason)` cancels queued or expired work immediately and requests cooperative cancellation for live attempts. Persisted cancellation wins over completion and recovery without consuming retries.

## Inspect runtime, history, and analytics

- Call `JobSchedulerFacade.GetRuntimeOverviewAsync()` to inspect configuration, store identity, local readiness and published owners. On success, `result.Data.Coordination` contains the retained grants and the store's observation time when available. A null snapshot means no observation was captured. Reading the snapshot does not acquire or renew leases or expose fencing tokens.
- `GetOverviewAsync()` returns the first 500 definitions at most, their retained total and scope-wide queue counts. `QueryOperationalSummariesAsync(new JobDefinitionQuery())` and `GetOperationalSummaryAsync(new JobId(ownerKey, jobKey))` show each definition's cursor, suspension state, latest execution, and active queue counts.
- `QueryExecutionsAsync(query)` returns bounded pages (max 200). Lists, samples, operational summaries and execution mutations expose `JobExecutionSummary` without arguments or free-form messages. `GetExecutionAsync(instanceId)` adds retained history metadata. Read `JobExecutionSensitiveDetail` separately for raw arguments, exceptions, log and cancellation messages. Local runtime failure messages stay in host diagnostics.
- `GetExecutionSampleAsync(query)` reads up to 2,000 newest matching records in one bounded operation and explicitly reports truncation.
- `GetExecutionDistributionAsync(query, bucketCount: 48)` (`bucketCount` 1–200) aggregates the full matching retained population before paging. It intentionally ignores `States`, sorting, and pagination so state facets remain comparable; `CompletedAfterUtc`/`CompletedBeforeUtc` switches bucketing from creation time to completion time.
- `GetExecutionAnalyticsAsync(new JobExecutionAnalyticsQuery { StartTimeUtc, EndTimeUtc })` computes exact durable aggregates over `[start, end)` (hourly ranges capped at 31 days; daily ranges at 366 days).

Key diagnostic distinctions:
- **Created vs completed cohorts:** in analytics, `StateTotals` counts executions **created** in `[start, end)`, whereas terminal outcomes, trends, rankings, and durations measure records **completed** in that window.
- **Compare job trends:** set `JobExecutionAnalyticsQuery.IncludeJobTrends = true` for a time comparison of ranked jobs. Each volume and failure row then includes `Trend` aligned to the snapshot's completion buckets, including zero-count intervals. The owner and job key together identify the row. The default is false and leaves each row's trend empty, saving the additional grouped read.
- **Attempts vs retries:** `ExecutionAttempt` counts worker claims, while `RetryAttempt` counts failures that consumed retries; they are not a progress ratio.
- **Presence vs health:** `Running` is a persisted lease state across the scope, not proof of local worker readiness; definition presence does not imply worker health. Absent definitions remain inspectable and policy-editable, but cannot be triggered or run.
- **Duration semantics:** only an uncompleted `Running` record measures elapsed duration to observation time; queued retries do not count waiting time as active duration.

Capacity skips increment `JobDefinition.SkippedCount` and update `LastSkippedAtUtc`. The execution ledger and time-window analytics include historical skipped records only. `ScheduledExecutionCount` counts automatic runs that reached a terminal state during the selected period after starting, including cancellations after dispatch. Lifetime capacity skips cannot establish a dispatch rate for a time window. Use the `monica.jobscheduler.occurrences.skipped` counter to measure new skips over time.

## Policy overrides and definition maintenance

Code declarations provide initial policy; operators edit overrides only. Read `GetDefinitionAsync(new JobId(ownerKey, jobKey))` and pass `ExpectedConcurrencyStamp = definition.Policy.ConcurrencyStamp` to `UpdatePolicyAsync`. A stale stamp returns a conflict; re-authorize before reloading and retrying. `UpdatePoliciesAsync` skips denied items and reports ordered per-item outcomes. If every item is denied, the outer result also fails and retains the report in `Data`.

Override rules to preserve:
- `null` override fields inherit the code declaration or scheduler default.
- A present `JobDescriptionOverride` or `JobScheduleBoundaryOverride` with `Value = null` explicitly clears the declared value.
- `MaxRetainedHistoryRecords = 0` **disables** count-based retention rather than inheriting the default or deleting history.
- Schedule overrides cannot change the host's configured cron time zone.

History maintenance uses `IJobSchedulerStore.CleanupHistoryAsync`. Each bounded pass removes terminal records exceeding either stored limit, counting overlaps once. Continue from `LastScannedJob` until `CompletedScan`. Missing definitions use `MaxRetainedOrphanedExecutions`.

To remove obsolete definitions or retire a discontinued owner (rejected on Manual hosts):

```csharp
var preview = await facade.PreviewDefinitionCleanupAsync(
    [new JobId("retained-owner", "removed-job")],
    cancelQueued: false,
    cancellationToken);
if (preview.IsSuccess() && preview.Data is { } plan && plan.Eligible.Count > 0)
{
    var applied = await facade.RemoveDefinitionsAsync(plan.ToRequest(), cancellationToken);
}
```

- `PreviewDefinitionCleanupAsync` accepts up to 100 exact `JobId` pairs; `RemoveDefinitionsAsync` binds publication, policy, and queued-identity fingerprints atomically and rejects the entire request with `Changed` or `Blocked` if prerequisites drift (no partial removal).
- With `CancelQueued = true`, every target must also pass `Cancel` before any removal. Explicit cancellation is capped at 1,000 items. Running records and unreleased leases block removal even after lease expiry.
- Successful removal deletes the job row including policy and cursor while keeping self-contained execution history queryable in the ledger.
- `PreviewOwnerRetirementAsync` / `RetireOwnerAsync` permanently fences a stopped owner against future publication and claims; never use retirement for a temporary deployment outage.

## Troubleshooting

| Symptom | Cause and action |
| --- | --- |
| `InvalidCastException` reading `System.Int64` from `double precision` during distribution or analytics on GaussDB/Vastbase | Some server configurations evaluate `bigint / bigint` as floating point, which can also round bucket edges. Ensure the EF Core provider is on the tick-offset grouping / remainder-adjusted quotient queries and verify creation and completion aggregates against the deployed database build. |
| Slow timeline or completion-window analytics queries | Verify the application's `JobSchedulerDbContext` migration chain includes both `(SchedulerScopeKey, CreatedAtUtcTicks, InstanceId)` and the partial `(SchedulerScopeKey, CompletedAtUtcTicks, InstanceId)` (`WHERE CompletedAtUtcTicks IS NOT NULL`) indexes. Raising store concurrency does not compensate for missing indexes. |
| Cleanup or retirement rejected with `Changed` / `Blocked` | Rebuild the preview after checking active running executions, unreleased leases, or concurrent manifest/policy changes; verify the host is not in Manual mode. |
| Operator UI setup or panel semantics | See [scheduler workbench](scheduler-workbench.md). |
