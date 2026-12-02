# Operate scheduled work

Register [JobScheduler](scheduler.md) with a store and scope before exposing operator actions. `JobSchedulerFacade` is the host-facing API for definitions, policies, queueing, history, analytics, and maintenance. Every method returns `Result<T>`; check status and `Data`.

**Authorization boundary:** `JobSchedulerFacade` does not authorize callers. Every exposing API or UI must enforce authorization before each read and mutation, including policy-conflict reloads.

**Opaque identities:** treat `OwnerKey`, `JobKey`, and `InstanceId` as exact, case-sensitive opaque strings. Never trim, normalize, or substitute substring search when an exact identity is required.

## Enqueue, trigger, and cancel

In application code, enqueue local typed triggered jobs through `ITriggeredJobManager`:

```csharp
var instanceId = await triggeredJobs.EnqueueAsync(
    new RefreshOrderArgs { OrderId = 42 },
    delay: TimeSpan.FromMinutes(5),
    cancellationToken: cancellationToken);
```

For operator commands through `JobSchedulerFacade`:
- `TriggerAsync(new JobTriggerRequest { OwnerKey, JobKey, JobArgs })` queues a present, enabled triggered definition; `JobArgs` JSON must match its declared argument contract.
- `RunRecurringNowAsync(new JobRecurringRunNowRequest { OwnerKey, JobKey })` queues an immediate execution for a present recurring definition without advancing its schedule cursor, even while automatic scheduling is paused.
- Both trigger methods accept an optional caller-supplied `InstanceId` for idempotent retries.
- `CancelExecutionAsync(instanceId, reason)` cancels queued work or requests cooperative cancellation of a running attempt.

## Inspect runtime, history, and analytics

- Call `JobSchedulerFacade.GetRuntimeOverviewAsync()` to inspect configuration, store identity, local readiness and published owners. On success, `result.Data.Coordination` contains the retained grants and the store's observation time when available. A null snapshot means no observation was captured. Reading the snapshot does not acquire or renew leases or expose fencing tokens.
- `GetOverviewAsync()` returns a scope summary; `QueryOperationalSummariesAsync(new JobDefinitionQuery())` and `GetOperationalSummaryAsync(new JobId(ownerKey, jobKey))` show each definition's cursor, suspension state, latest execution, and active queue counts.
- `QueryExecutionsAsync(query)` returns bounded pages (max 200) **without** attempt history; `GetExecutionAsync(instanceId)` returns the full retained attempt history for one instance.
- `GetExecutionSampleAsync(query)` reads up to 2,000 newest matching records in one bounded operation and explicitly reports truncation.
- `GetExecutionDistributionAsync(query, bucketCount: 48)` (`bucketCount` 1–200) aggregates the full matching retained population before paging. It intentionally ignores `States`, sorting, and pagination so state facets remain comparable; `CompletedAfterUtc`/`CompletedBeforeUtc` switches bucketing from creation time to completion time.
- `GetExecutionAnalyticsAsync(new JobExecutionAnalyticsQuery { StartTimeUtc, EndTimeUtc })` computes exact durable aggregates over `[start, end)` (hourly ranges capped at 31 days; daily ranges at 366 days).

Key diagnostic distinctions:
- **Created vs completed cohorts:** in analytics, `StateTotals` counts executions **created** in `[start, end)`, whereas terminal outcomes, trends, rankings, and durations measure records **completed** in that window.
- **Attempts vs retries:** `ExecutionAttempt` counts worker claims, while `RetryAttempt` counts failures that consumed retries; they are not a progress ratio.
- **Presence vs health:** `Running` is a persisted lease state across the scope, not proof of local worker readiness; definition presence does not imply worker health. Absent definitions remain inspectable and policy-editable, but cannot be triggered or run.
- **Duration semantics:** only an uncompleted `Running` record measures elapsed duration to observation time; queued retries do not count waiting time as active duration.

## Policy overrides and definition maintenance

Code declarations provide initial policy; operators edit overrides only. Read `GetDefinitionAsync(new JobId(ownerKey, jobKey))` and pass `ExpectedConcurrencyStamp = definition.Policy.ConcurrencyStamp` to `UpdatePolicyAsync`. A stale stamp returns a conflict; re-authorize before reloading and retrying. `UpdatePoliciesAsync` applies bounded batches independently and reports per-item outcomes.

Override rules to preserve:
- `null` override fields inherit the code declaration or scheduler default.
- A present `JobDescriptionOverride` or `JobScheduleBoundaryOverride` with `Value = null` explicitly clears the declared value.
- `MaxRetainedHistoryRecords = 0` **disables** count-based retention rather than inheriting the default or deleting history.
- Schedule overrides cannot change the host's configured cron time zone.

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
- Default cleanup does not cancel queued work (explicit cancellation is capped at 1,000 items). Running records and unreleased leases block removal even after lease expiry.
- Successful removal deletes the definition, policy, cursor, and idle gate while keeping self-contained execution history queryable in the ledger.
- `PreviewOwnerRetirementAsync` / `RetireOwnerAsync` permanently fences a stopped owner against future publication and claims; never use retirement for a temporary deployment outage.

## Troubleshooting

| Symptom | Cause and action |
| --- | --- |
| `InvalidCastException` reading `System.Int64` from `double precision` during distribution or analytics on GaussDB/Vastbase | Some server configurations evaluate `bigint / bigint` as floating point, which can also round bucket edges. Ensure the EF Core provider is on the tick-offset grouping / remainder-adjusted quotient queries and verify creation and completion aggregates against the deployed database build. |
| Slow timeline or completion-window analytics queries | Verify the application's `JobSchedulerDbContext` migration chain includes both `(SchedulerScopeKey, CreatedAtUtcTicks, InstanceId)` and the partial `(SchedulerScopeKey, CompletedAtUtcTicks, InstanceId)` (`WHERE CompletedAtUtcTicks IS NOT NULL`) indexes. Raising store concurrency does not compensate for missing indexes. |
| Cleanup or retirement rejected with `Changed` / `Blocked` | Rebuild the preview after checking active running executions, unreleased leases, or concurrent manifest/policy changes; verify the host is not in Manual mode. |
| Operator UI setup or panel semantics | See [scheduler workbench](scheduler-workbench.md). |
