# OpenTelemetry signals and local metrics

Use SDK exporters for telemetry leaving the process, and Monica's in-process collector (`/opentelemetry-dashboard`) to inspect exact instruments and retained observations on the current host. Neither local collection nor the snapshot endpoint provides durable or cross-instance storage. For process-counter history see [Runtime Metrics](metrics.md); for authoring new instruments use `$monica-opentelemetry`.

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

- **OTLP and console** exporters use `UseOtlpExporter(endpoint?)` (gRPC by default, for enabled signals), `UseOtlpExporterFromEnvironment()` (all three signals via `OTEL_EXPORTER_OTLP_*`), or `UseConsoleExporter()`. The two OTLP modes are mutually exclusive.
- `UsePrometheusEndpoint(path: "/metrics")` registers the **Prometheus metrics exporter**. To map the scrape route with `app.MapMonica()`, set `EnableMinimalApi = true` in `AddOpenTelemetry`. Only an unset module option inherits the host's `EnableMinimalApiByDefault` (default `false`).
- **Traces & logs are opt-in:** call `UseTracing("SourceName")` and `UseLogging()`. The host logger factory supplies formatted messages and native scopes by default. Optional [Serilog logging](logging.md) can be registered in either order. Configure shared category levels with `Logging:LogLevel`. Serilog sink filters do not affect OpenTelemetry export.
- `UseTracing()` includes `Monica.Application.Invocation`. Find a business action by `monica.operation.id` across local execution, public HTTP and internal RPC. Filter by `monica.role.id` and `monica.transport`. A client span names the target AppId, the execution span identifies the receiving app and binding. Keep invocation IDs on traces only. Use the W3C trace context to follow individual requests across hosts.
- **Manual mode** (`Application:AutonomousWork = false`) holds Monica-configured OTLP export. It leaves in-process collection, console output, and Prometheus settings unchanged.
- **Resource defaults:** `ResourceServiceName` / `ResourceServiceVersion` default to the application assembly, and `DeploymentEnvironment` defaults to `Deployment:Scope`.

## Application role isolation

Hosts using `AddApplicationModel()` publish meter `Monica.ApplicationModel` (`ApplicationRoleMetricNames.MeterName`), included by the default `Monica.*` pattern:

| Instrument | Meaning | Tags |
| --- | --- | --- |
| `monica.application.role.state` | Current state per assigned role (`0` Healthy, `1` Degraded, `2` Faulted; inactive/initializing omitted) | `role_id`, `criticality`, `fault_stage` |
| `monica.application.role.quarantined_requests` | Actual requests refused on this instance (excludes probes/polling) | `role_id`, `transport` (`http` or `local`) |

See [application model](../../monica-infra-hosting/references/application-model.md) for quarantine and readiness rules.

## In-process collector and dashboard

Grant `OpenTelemetry.View` for the dashboard, scoped facade, snapshot route and Prometheus scrape endpoint. Instrument dimensions and raw tag values can expose host or application details. Configure the scraper identity for this sensitive permission. The exporter alone grants no access.

`monica.AddOpenTelemetryUI()` enables the in-process collector. `UIOpenTelemetryDashboardPage` owns both the primary route `/opentelemetry-dashboard` and `/opentelemetry-dashboard/series`. Both require `OpenTelemetry.View` and have separate entries in the optional Shell. See `$monica-infra-ui` → `references/shell-and-access.md` for page authorization. `UseInProcessCollector()` enables `OpenTelemetryFacade.GetSnapshotAsync()`. Its optional `GET /opentelemetry/snapshot` route follows the same Minimal API setting as the Prometheus route.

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
- **Missing local instrument or `/opentelemetry/snapshot` 404:** check `MeterPatterns`, `UseInstrumentationMetersInProcessCollector`, `MaxTagSetsPerInstrument`, and `EnableMinimalApi`.
