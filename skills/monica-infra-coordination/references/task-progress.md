# Report and observe task progress

Use `Monica.StateStore.TaskProgress`. One execution has one writer. Give it to the layer that knows the business result, including any required commit.

## Register once per host

`monica.AddTaskProgress()` uses local memory. To share snapshots, [configure a distributed provider](state-stores.md#register-default-distributed-and-keyed-stores) and use `monica.AddTaskProgress().UseDistributedStorage()` on each host with the same store, key prefix and JSON contract. `Retention` defaults to 30 minutes after each write. Allow for the longest silent phase.

## Report and finish

Inject `ITaskProgressService` as `progress`. Workers take only `IProgress<ProgressUpdate>?` and a `CancellationToken`.

```csharp
await using var run = await progress.StartAsync(cancellationToken: ct);
var outcome = ProgressOutcome.Failed;
try
{
    await WriteRowsAsync(rows, run, ct);
    run.Report(new(rows.Count, rows.Count, Phase: "Uploading"));
    await UploadAsync(ct);
    outcome = ProgressOutcome.Succeeded;
}
catch (OperationCanceledException) when (ct.IsCancellationRequested)
{
    outcome = ProgressOutcome.Cancelled;
    throw;
}
finally
{
    // Progress is advisory. Preserve the business result even if publication fails.
    try { await run.FinishAsync(outcome); }
    catch (Exception ex) { logger.LogWarning(ex, "Could not finish progress {RunId}", run.RunId); }
}
```

- Each `Report(new(completed, total, phase, message))` replaces the whole observation without I/O. Use absolute counts, aggregate parallel work first and omit unknown totals. Automatic writes coalesce changes at most once per second. Before notifying observers, use the snapshot returned by `await run.FlushAsync(ct)` if visibility matters.
- Only an explicit outcome confirms the result. Check business result envelopes even when no exception was thrown. All rows can be written while upload is pending. Use a live publication token after cancellation. Disposal without a result attempts `Interrupted`. A crash can leave a running snapshot until expiry.
- Automatic failures are logged. Start, lookup, flush and finish propagate storage errors. A failed finish keeps the local outcome in `run.Current`. Isolate optional progress failures from business retries.

## Coordinate services in the backend

- **Short call.** The caller reports a phase and checks the response.
- **Long remote phase.** Give the remote worker a fresh child GUID. Only it calls `StartAsync(childId, ct)`. Until the call ends, read `GetAsync(childId, ct)` at display cadence or consume application notifications. The caller alone writes overall progress and sends one view to the UI. With equal weights, halfway through phase two of two gives 75%. Show a phase when weights are unknown.
- **Queued work.** Return a scheduler or business ID. The worker starts a fresh run per attempt. The scheduler tracks attempts, retries and execution status. Persist any resumable business checkpoints and output in the application.

Reconnect with `await progress.GetAsync(runId, ct)`. Missing means unknown. Never reuse a run ID or take over a writer. Bind public IDs to the current attempt, reject stale attempts and compare `Revision` only within a run. Gaps are expected.

## Cancel an attempt

Authorize reads and cancellation against the current attempt. For a scheduled job, use the supplied execution token and `$monica-infra-jobs` → `references/scheduler-operations.md#enqueue-trigger-and-cancel`.

For independent cross-host work, configure `monica.AddCancellationManager().UseDistributedCancellation()` with a shared store.

1. Before exposing cancellation, obtain `await manager.GetOrCreateTokenAsync(key, ct)` with a unique key for this attempt. Link it to local cancellation and pass the linked token to the work.
2. After authorization, the control endpoint calls `CancelTokenAsync(key, ct)`. An absent key receives no signal. A cancellation request alone cannot confirm the outcome.
3. Once work stops, finish the run and call `DeleteTokenAsync` with a live cleanup token. Never reuse the attempt key.
