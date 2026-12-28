# Execution timing

Use `Monica.Profiling` to collect measurements. A host can add `Monica.Profiling.UI` to browse them without installing `Monica.Core.UI`. The `eventbus` group includes `eventbus.handler` and `eventbus.batch-handler` across providers.

Timing is opt-in. `AddExecutionTimingUI()` alone shows that recording is disabled and installs no timing behavior. Keep job progress and remaining-time estimates with their owner. For example, at a successful batch commit share the committed item count and elapsed time for that run. Report an unknown estimate until the run has a positive sample.

`monica.AddExecutionTiming()` installs an ordered behavior for business operations on the shared typed execution pipeline (including generic hosts). If measurements are missing, inspect the effective plan in `$monica-infra-execution` (`references/execution-pipeline.md`).

## Register inline or batch aggregation

```csharp
monica.AddExecutionTiming(); // Inline aggregation, immediately queryable.
// Or reduce hot-path aggregation overhead (adds HostedService dependency):
monica.AddExecutionTiming().UseBackgroundBatchAggregation();
```

- Inline aggregation is the default. `UseBackgroundBatchAggregation()` flushes every `250 ms` and also flushes pending samples before reads.
- Grant `ExecutionTiming.View` for the workbench and scoped `ExecutionTimingFacade` (`GetStatisticsAsync()`, `GetRunningOperationsAsync()`). Statistics are per-host in memory. Use OpenTelemetry metrics for multi-instance history.

## Companion UI and measurement scope

`AddExecutionTimingUI()` exposes `/execution/timing` (`AutoRefreshIntervalMs` defaults to `2000 ms`; non-positive selects manual refresh; pausing stops polling, not recording). The completed and running registers have separate query and page keys (`q`/`page` and `rq`/`rpage`). Changing either search resets only its own page. Timestamps follow `$monica-ui-components` (`references/time-display.md`).

- **Exact identities:** `OperationKey` identifies completed aggregates (`?op=<key>`) and `InvocationId` identifies running invocations (`?inv=<id>`).
- The `Application operations` filter selects `application.operation` samples from typed clients and HTTP receivers. Timing results carry the execution point separately from the operation key.
- **Drift signals:** require ≥3 completed samples and a positive mean (spike: ≥2× mean and ≥50 ms slower; lingering running call: ≥1 s and ≥2× mean).
- **Scope caveats:** counts accumulate per host without outcome splits; summary **mean of key means** weights each key equally; rates divide cumulative completions by minutes since first completion (minimum 1 min); allocation is optional (`null` ≠ zero), and percentiles/history are not tracked.
