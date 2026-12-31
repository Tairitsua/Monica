# OpenTelemetry signals and local metrics

Use SDK exporters for telemetry leaving the process, and Monica's in-process collector (`/telemetry`) to inspect exact instruments and retained observations on the current host. Local collection does not provide durable or cross-instance storage. For process-counter history see [Runtime Metrics](metrics.md); for authoring new instruments use `$monica-opentelemetry`.

The `Monica.AI.Skills` package emits `agent.tool.invoke` spans on the `Monica.Skills` activity source. Monica includes that source in tracing. Correlate `agent.endpoint`, `agent.tool.id` and `agent.tool.outcome` with the downstream HTTP or execution span on the same trace. The invocation log omits arguments and response bodies.

## Register SDK exporters and signals

`AddOpenTelemetry()` wires metrics plus ASP.NET Core, HttpClient, and built-in `System.Runtime` instrumentation with default meter pattern `Monica.*` and **no exporter enabled by default**:

```csharp
builder.AddMonica(monica =>
{
    monica.AddLogging();
    monica.AddOpenTelemetry()
        .UseTracing("Orders.Application")
        .UseLogging()
        .UseOtlpExporterFromEnvironment();
});
```

- **OTLP and console** exporters use `UseOtlpExporter(endpoint?)` (selected signals, shared `OTEL_EXPORTER_OTLP_ENDPOINT` and `OTEL_EXPORTER_OTLP_PROTOCOL` settings, gRPC by default), `UseOtlpExporterFromEnvironment()` (all three signals via `OTEL_EXPORTER_OTLP_*`), or `UseConsoleExporter()`. The two OTLP modes are mutually exclusive.
- **Traces & logs are opt-in:** call `UseTracing("SourceName")` and `UseLogging()`. The host logger factory supplies formatted messages and native scopes by default. Optional [Serilog logging](logging.md) can be registered in either order. Configure shared category levels with `Logging:LogLevel`. Serilog sink filters do not affect OpenTelemetry export.
- `UseTracing()` includes `Monica.Application.Invocation` and `Monica.DataChannel`. Look for `channel.deliver` on channel delivery. Find a business action by `monica.operation.id` across local execution, public HTTP and internal RPC. Filter by `monica.role.id` and `monica.transport`. A client span names the target AppId, the execution span identifies the receiving app and binding. Keep invocation IDs on traces only. Use the W3C trace context to follow individual requests across hosts.
- **Manual mode** (`Application:AutonomousWork = false`) holds Monica-configured OTLP export. In-process collection, console output and host-configured exporters remain available.
- **Resource defaults:** `ResourceServiceName` / `ResourceServiceVersion` default to the application assembly, and `DeploymentEnvironment` defaults to `Deployment:Scope`.

For a logs-only OTLP host, disable the SDK meter provider. Tracing stays off unless selected. The independent local collector remains opt-in.

```csharp
monica.AddOpenTelemetry(options => options.EnableMetrics = false)
    .UseLogging()
    .UseOtlpExporter();
```

## Prometheus scraping

Reference `OpenTelemetry.Exporter.Prometheus.AspNetCore` in the web host. Add the exporter to the meter provider configured by Monica and map the scrape route in the host. For a host that already authenticates its scraper, grant the scraper's identity `OpenTelemetry.View` through [access control](../../monica-infra-web/references/access-control.md).

```csharp
using Monica.Core.Authorization;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using OpenTelemetry.Metrics;

var builder = WebApplication.CreateBuilder(args);
builder.AddMonica(monica => monica.AddOpenTelemetry());
builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddPrometheusExporter());

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.MapPrometheusScrapingEndpoint("/metrics")
    .WithMonicaEndpoint()
    .WithMetadata(new OperationalAccessContract())
    .RequirePermission(OpenTelemetryPermissions.View);
app.Run();
```

The example denies access until the host grants the permission. `WithMonicaEndpoint()` applies the configured Monica port policy. The scrape endpoint works independently of the dashboard and its in-process collector.

## Business execution outcomes

The typed pipeline publishes meter `Monica.Execution` through `IMeterFactory`. It records one `monica.execution.executions` increment and one `monica.execution.duration` observation in seconds for each finished business execution, including short circuits. The only tags are `point` (a stable subsystem boundary such as `application.operation`) and `outcome`.

| Outcome | Meaning |
| --- | --- |
| `completed` | Successful result or a normally completed operation without a failed outcome |
| `rejected` | A returned 4xx result or a 4xx `BusinessException` |
| `canceled` | An `OperationCanceledException` reaches the execution boundary |
| `failed` | Other failed envelopes, failed adapter outcomes or exceptions |

A job retry is a new attempt. Nested handlers have their own executions. Use `monica.invocation.remote.duration` for transport calls and DataChannel write metrics for `completed`, `not_started` and `indeterminate` delivery. An indeterminate write needs reconciliation before replay. Exception log counts and execution failures answer different questions. Clearing local evidence never resets these instruments.

## In-process collector and dashboard

Grant `OpenTelemetry.View` for the dashboard and scoped facade. Instrument dimensions and raw tag values can expose host or application details.

Use `monica.AddOpenTelemetryUI()` to expose the pages. Without explicit `UseInProcessCollector()` they report that local collection is disabled and leave the SDK and collector unchanged. `OpenTelemetryDashboardPage` owns both the primary route `/telemetry` and `/telemetry/series`. Both require `OpenTelemetry.View` and have separate entries in the optional Shell. See `$monica-infra-ui` → `references/shell-and-access.md` for page authorization. `UseInProcessCollector()` registers a host-owned collector. Resolve `OpenTelemetryFacade` in the caller's scope and use `GetSnapshotAsync()` for this process or `GetDashboardSnapshotAsync(instrumentId, seriesKey)` for one series.

```csharp
builder.AddMonica(monica =>
{
    monica.AddOpenTelemetry(options =>
        {
            options.MeterPatterns = ["Orders.*"];
            options.SamplesPerSeries = 600;
            options.MaxTagSetsPerInstrument = 200;
        })
        .UseInProcessCollector()
        .UseInstrumentationMetersInProcessCollector(false);
    monica.AddOpenTelemetryUI();
});
```

Each instrument snapshot requires an opaque `InstrumentId` assigned by the collector. Use this ID for selection and correlation across snapshots within the same collector lifetime. Identical meter and instrument names can belong to distinct instruments. Both JSON and diagnostic Prometheus exports include the collector ID.

The series page opens searchable instrument and tag-set dialogs. Picking a result updates the exact series in the address. Closing a picker keeps the previous selection. Export reads a bounded snapshot on demand. The JSON and diagnostic Prometheus tabs share that snapshot until the next explicit read. Closing the dialog clears the preview and discards late results.

| Option | Default | Local collector behavior |
| --- | --- | --- |
| `SamplesPerSeries` | `600` | Ring-buffer capacity per exact tag-set series (not a guaranteed time duration) |
| `MaxTagSetsPerInstrument` | `200` | Max admitted tag sets per instrument; excess observations increment `DroppedSamples` and set `Overflow` |
| `ObservableInstrumentInterval` | `1 s` | Local observable callback cadence (independent of page polling and SDK intervals) |
| `IncludeInstrumentationMetersInProcessCollector` | `true` | Subscribes local collector to enabled built-in instrumentation meters |

Key local measurement semantics:
- **Empty pattern trap:** an empty normalized `MeterPatterns` list subscribes the local collector to **all published meters** (does not disable collection or add an SDK wildcard).
- **Values & histograms:** numeric samples are stored as `double` (NaN/Inf preserved as `"NaN"`/`"Infinity"`/`"-Infinity"` in JSON). `Delta` is the difference between the two latest points (not a rate). Histogram stats describe only finite retained points in one selected series—not lifetime SDK aggregates.
- **Dashboard copy formats:** JSON summary omits sample arrays; Prometheus clipboard copy emits `monica_diagnostic_*` noncumulative gauges (use the SDK Prometheus endpoint for real scraping).

## Diagnose a metric in the workbench

1. Open **Operations → Telemetry → OpenTelemetry Metrics**. Review overflow and near-cap instruments on the cardinality ladder. Distinct counts describe retained tag values. The summary flags non-finite latest readings and deltas across series.
2. Open an instrument in **Series Workbench** and select an exact tag set. Combine values from different tag keys in the selector to narrow the list. You can clear one key or reset all facets before selecting a series. Histograms show percentiles from the retained finite window. The optional logarithmic display groups that window at positive 1–2–5 edges. Counter increments show adjacent differences.
3. Inspect a retained sample for its original binary64 value and exact UTC timestamp. The evidence stays frozen while the page rereads the collector. Instrument and sample links depend on the current process and retention window.

Page reads start in Manual mode and can switch to one- or five-second polling. The collector reports its effective observable callback interval independently of the selected polling interval.

## Troubleshooting

- **No exported measurements:** verify an exporter was explicitly registered, `AutonomousWork` is not holding OTLP export, and custom meter/source names are subscribed.
- If a local instrument is missing, check `UseInProcessCollector()`, `MeterPatterns`, `UseInstrumentationMetersInProcessCollector` and `MaxTagSetsPerInstrument`.
