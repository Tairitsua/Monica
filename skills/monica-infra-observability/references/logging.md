# Logging and local inspection

Use standard `ILogger<T>` and named structured fields. For handled channel and worker exceptions, use the explicit [runtime identity and retention contract](observable-instances.md#write-one-native-exception-log). A Serilog sink filter and a host `ILoggerProvider` filter control different destinations. Include the IDs in the message template when a text sink renders only the message. Use structured export for field-based searches.


Inside `builder.AddMonica(...)`, register Serilog and optional [OpenTelemetry](opentelemetry-metrics.md) in either order.

```csharp
monica.AddLogging(options => options.EnableFileSink = false)
    .AddHttpLogging();
monica.AddOpenTelemetry().UseLogging();
```

The native `ILoggerFactory` delivers events independently to each provider. Set shared runtime thresholds in `Logging:LogLevel`. Serilog starts at `Verbose` to accept Trace and Debug. `Serilog:MinimumLevel` and sink filters restrict only Serilog. OpenTelemetry receives native scopes and needs its own exporter.

## HTTP summaries

`AddHttpLogging()` runs after routing in `app.UseMonica()`. Call `app.MapMonica()` next. Each combined Information event contains method, path, status and duration. The middleware category permits summaries under `Microsoft.AspNetCore: Warning`. Query, headers and bodies are excluded by default. Streaming responses pass through without full buffering.

Monica web hosts enforce at least Warning for `Microsoft.AspNetCore.Hosting.Diagnostics` across providers, preserving stricter thresholds. This suppresses built-in request events containing raw queries. Keep credentials out of application messages and logged paths.

Header allow lists start empty. For reviewed endpoints, import `Microsoft.AspNetCore.HttpLogging` and opt in to individual values or bounded body prefixes. Exclude sensitive routes with `.WithHttpLogging(HttpLoggingFields.None)`.

```csharp
monica.AddLogging().AddHttpLogging(options =>
{
    options.LoggingFields |= HttpLoggingFields.RequestHeaders | HttpLoggingFields.RequestBody;
    options.RequestHeaders.Add("X-Correlation-Id");
    options.RequestBodyLogLimit = 1024;
});
```

## Serilog sinks

- Console and file sinks default on. Their asynchronous queues may drop events when full. `EnableConsoleSink` removes only Microsoft's console provider. Debug, EventSource and custom providers remain.
- `ConfigureLogger` extends the default setup. `CustomLoggerFactory` replaces it and bypasses that callback. The host owns logger disposal.
- The template includes `SourceContext` and native `[{TraceId}/{SpanId}]`. Read `LogEvent.TraceId` and `LogEvent.SpanId`.
- `UniqueOverSpan` in `Monica.Logging.Extensions` filters Serilog sinks only. Matching rendered messages share a fixed window from first emission. At 16,384 active keys, new keys pass through untracked.
- Operator logs retain full exceptions independently of [response diagnostics](../../monica-infra-execution/references/exception-diagnostics.md).

## Rolling files and local inspection

`LogFileLocation.Resolve(options)` uses `LogFilePath` or `<LogDirectory>/Logs/<LogFileName>`, defaulting to `AppContext.BaseDirectory` and `<EntryAssembly>.log` (`Monica.log` without an entry assembly). Defaults are `RollOnFileSizeLimit = true`, `FileSizeLimitBytes` of 1 GiB, `RollingInterval.Infinite`, `RetainedFileCountLimit = 31` and `RetainedFileTimeLimit = null`. Retention runs on open or roll. Disabling size rolling stops writes at the cap until another roll occurs.

Register `monica.AddLoggingUI()` from `Monica.Logging.UI` to enable the Console reader with or without `AddUIShell()` (`$monica-infra-ui`, `references/shell-and-access.md`). The local reader at `/logging-monitor` follows the latest matching period and numeric sequence, such as `app20261216_001.log`. Rotation resets the window and generation. Selecting a file under `/logging-monitor/files` pins it across polls. Opening line evidence preserves the reader’s file selection. To resume automatic selection, choose **Use latest file**, reopen the reader without `?file=` or call `LogReadingSession.SwitchToFileAsync(null, initialLines)`. Switching the file starts the new reader paused. Use **Follow** to start polling.

The monitor and file catalog require `Logging.View`. Both pages borrow one reader per Blazor circuit. Moving between them preserves the selection, filters and following state. Leaving the workspace or ending the circuit retires the reader. Grant `Logging.Download` separately for file downloads and reader exports. Both permissions expose potentially sensitive application data.

| UI option | Default | Effect |
| --- | --- | --- |
| `DefaultFetchLines` | 500 | Initial complete lines |
| `MaxDisplayLines` | 5,000 | Visible cap, raw retention twice this |
| `PollingInterval` | 1 s | Follow cadence |
| `DefaultOnlyCapture` | true | Hide nonmatching rows |
| `LogDirectory` | Sink directory | Override inspection root without moving writer |

Only LF-terminated UTF-8 lines appear. Stack continuations have Unknown severity. Keyword searches cover the full line, ignoring case. For empty views check the selected path, file sink, incomplete lines, filters and read errors. `ReadContextAsync` checks generation and target text against immutable snapshots.

The only download route, `GET /logging-ui/files/{*filePath}`, streams original file bytes under the host’s UI port policy and rejects traversal and symbolic links. The monitor sends exports through its circuit. `LogReadingSession.ExportBufferAsync()` includes all retained lines regardless of filters. `LogReadingSession.ExportSnapshot(snapshot)` includes the frozen visible lines. Both use UTF-8 with LF terminators.

For a custom in-process reader, inject `LogReadingSessionFactory` from `Monica.Logging.UI.State` and use `await using var reader = factory.Create();`. Call `InitializeAsync(initialLines, cancellationToken)` for the latest file. For listing or raw file access, inject `LogFileQueryService` from `Monica.Logging.UI.Support` and dispose streams returned by `OpenFileAsync`. Custom callers must authorize these operations.
