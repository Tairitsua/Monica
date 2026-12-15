# Logging and local inspection

Both monitor pages and the optional `GET /logging-ui/files` catalog require `Logging.View`. Grant `Logging.Download` separately for file downloads, current-buffer export and session export actions. The two download routes remain protected even with optional Minimal APIs disabled. Treat both permissions as sensitive because log records can contain application data.

Register `monica.AddLogging()` inside `builder.AddMonica(...)` to install Monica's Serilog provider during builder composition. It clears existing logging providers.

```csharp
monica.AddLogging(options =>
{
    options.EnableFileSink = false;
    options.EnableTraceIdEnricher = true;
});
```

## Sink configuration and forwarding

- **Console & file sinks:** both default to enabled (`EnableFileSink = false` for console-only deployments). `ConfigureLogger` adds enrichers/filters/sinks without owning logger disposal; `CustomLoggerFactory` replaces the default Serilog setup and bypasses `ConfigureLogger`.
- **File location & rolling:** `LogFileLocation.Resolve(ModuleLoggingOption)` uses `LogFilePath` if nonblank, otherwise `<LogDirectory>/Logs/<LogFileName>` (`AppContext.BaseDirectory` and `<EntryAssembly>.log` by default). Defaults: `FileSizeLimitBytes = 1 GiB`, `RollOnFileSizeLimit = false`, `RollingInterval = Infinite`, `RetainedFileCountLimit = 31`, `RetainedFileTimeLimit = null`. Retention is enforced on file open/roll only.
- **Request/response logging:** opt in via `AddRequestResponseLoggingMiddleware(disableRequest?, disableResponse?)` (runs before routing and can capture bodies). Operator exception logs always capture full exceptions regardless of [response diagnostic visibility](../../monica-infra-execution/references/exception-diagnostics.md).
- **Sensitive query paths:** `SensitiveQueryStringPathPrefixes` (empty by default) drops ASP.NET Core hosting events carrying non-empty query strings under matching path prefixes.
- **OpenTelemetry forwarding:** `ForwardToProviders` defaults to `false`; set `true` when forwarding Serilog events to `AddOpenTelemetry().UseLogging()` (avoid duplicate console exporters).
- **Repeated messages:** `UniqueOverSpan` in `Monica.Logging.Extensions` deduplicates rendered messages matching its predicate for a fixed span from the first emission. Repeated hits do not extend the window. When 16,384 distinct active messages are tracked, new keys pass through untracked while existing keys remain deduplicated.

## Local log-file workbench (`AddLoggingUI`)

`monica.AddLoggingUI()` (package `Monica.Logging.UI`) exposes `/logging-monitor` (file reader) and `/logging-monitor/files` (directory catalog) under the host's shell access policy (`$monica-infra-ui`, `references/shell-and-access.md`). It reads local files only—it does not subscribe to `ILogger` or external log aggregators.

```csharp
monica.AddLoggingUI(options =>
{
    options.DefaultFetchLines = 500;
    options.MaxDisplayLines = 5000;
    options.PollingInterval = TimeSpan.FromSeconds(1);
});
```

| Option | Default | Effect |
| --- | --- | --- |
| `DefaultFetchLines` | `500` | Initial tail window of complete physical lines |
| `MaxDisplayLines` | `5,000` | Visible line cap (raw buffer retains `2 × MaxDisplayLines`, default 10,000) |
| `PollingInterval` | `1 s` | Follow polling cadence |
| `DefaultOnlyCapture` | `true` | Keyword filter hides non-matching rows initially |
| `LogDirectory` | Unset (resolved sink dir) | Overrides allowed UI inspection root without moving the writer (symlinks and parent traversal rejected) |

## Reader semantics and export endpoints

- **UTF-8 physical lines:** readers emit LF-terminated physical lines; multi-line stack continuations stay separate lines (`Unknown` severity). Keyword matching is ordinal case-insensitive across the full line.
- **Detached snapshots & context:** `LogReadingSession` returns immutable `ScreenLogSnapshot` records with monotonic view versions; `ReadContextAsync(LogLineRequest)` validates source generation and target text before returning surrounding lines.
- **Endpoints:** `GET /logging-ui/files/{*filePath}` streams original file bytes (required UI endpoint, subject to host authorization); `GET /logging-ui/files` follows `EnableMinimalApi`; `LogReadingSession.ExportBufferAsync()` / `ExportSnapshot(...)` produce UTF-8/LF normalized exports; `GET /logging-ui/current/export` serves the host buffer.
- **Troubleshooting empty reader:** distinguish missing file, empty/unfinished line, active filter, and read failure; verify `EnableFileSink`, resolved path, and any `ModuleLoggingUIOption.LogDirectory` override.
