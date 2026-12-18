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
- **Queued work.** Return a scheduler or business ID. The worker starts a fresh run per attempt. The scheduler owns queue state, cancellation, checkpoints, retries and results.

Reconnect with `await progress.GetAsync(runId, ct)`. Missing means unknown. Never reuse a run ID or take over a writer. Bind public IDs to the current attempt, reject stale attempts and compare `Revision` only within a run. Gaps are expected.

Authorize reads and cancellation in the application. For independent cross-host cancellation, use `monica.AddCancellationManager().UseDistributedCancellation()`, link a per-run signal to local cancellation and delete it at the end.
