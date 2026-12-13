# Runtime and lease metrics

## .NET runtime metrics

Enable `AddOpenTelemetry()` and select an [exporter](opentelemetry-metrics.md) to collect the built-in `System.Runtime` meter. It reports process CPU time, working set, allocation totals, GC counts and pause time, heap size and fragmentation by generation, and thread-pool activity. Use rates of the cumulative CPU time and allocation counters for CPU and allocation trends. Match the units and observation boundary from the [.NET runtime metric catalog](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/built-in-metrics-runtime).

Use the configured time-series backend for historical trends. The optional OpenTelemetry UI can inspect the current host's `System.Runtime` instruments and retained series. Use [Memory analysis](memory-analysis.md) for a current snapshot and the latest completed collection.

## Coordinator lease metrics

`LeaseCoordinator` emits the `Monica.Locker.Leases` meter through the optional host-owned `IMeterFactory`. Follow shared coordinator leases (`$monica-infra-coordination` → `references/leases.md#coordinator-metrics`) for factory registration, direct construction and lifecycle ownership. Monica OpenTelemetry's default `Monica.*` selection includes this meter; an SDK-only host can select `LeaseMetricNames.MeterName` from `Monica.Locker.Leases.Metrics`. Exporters and the in-process OpenTelemetry collector remain explicit host choices. The Runtime Metrics page does not collect these instruments.

| Instrument | Type and unit | Tags | Meaning |
| --- | --- | --- | --- |
| `monica.locker.lease.operations` | `Counter<long>`, operations | `operation`, `result` | Completed coordinator waits on acquire, renew and release store calls. |
| `monica.locker.lease.operation.duration` | `Histogram<double>`, seconds | `operation`, `result` | Time waiting on the submitted store operation, including waits ended by the local deadline. It excludes waiting to enter the coordinator and standby backoff. |
| `monica.locker.lease.terms.ended` | `Counter<long>`, terms | `reason` | Locally supervised terms retired once, using the first retirement reason. |

`operation` is `acquire`, `renew` or `release`. `result` is `success`, `contended` (an unavailable acquisition), `lost` (a rejected renewal or conditional release), `cancelled`, `timeout` or `failed`. A request that times out is counted when the coordinator stops waiting; an eventual reply adds no second result and cannot revive a retired term. Cached grants, local backoff, snapshots and calls made directly to a lease store do not emit coordinator operation measurements. A successful store reply does not prove that enough local validity remains to admit work or that any business mutation committed.

`reason` is `expired`, `renewal_rejected`, `renewal_timeout`, `renewal_failed` or `stopped`. Normal coordinator shutdown uses `stopped`; exclude it when diagnosing ownership loss. Repeated retirement/disposal does not increment the counter again. Concurrent loss and shutdown record whichever retirement occurs first, so these observations are not an audit of every possible cause.

Tags contain no scope, resource, holder, term, exception text or other instance-specific values. Measurements aggregate coordinators using the same host factory, including different roles and authorities; use explicit diagnostic snapshots or logs for a specific resource. These are coordinator-role measurements, not per-message Outbox delivery or job-execution claim counters, and they are never the source of truth for ownership, fencing or business state. Missing measurements do not prove an idle or healthy coordinator.

Instrument-publication and measurement-listener exceptions are isolated from lease operations. Standard .NET metric callbacks still run synchronously: listeners must be fast and nonblocking. The module creates no background telemetry work, polls no store and retains no duplicate counter state.

Behavior evidence: `tests/Test.Monica.Hosting/Locker/Leases/LeaseCoordinatorMetricsTests.cs` covers shared and isolated host factories, contention, renewal loss/deadlines, late replies, one-time retirement and throwing observers.

## OpenTelemetry metrics

Registration, exporters, local retained windows, exact series selection, histogram statistics and diagnostic copy formats are owned by [OpenTelemetry metrics](opentelemetry-metrics.md). For authoring module instruments rather than consuming them, use OpenTelemetry development in `$monica-opentelemetry`.
