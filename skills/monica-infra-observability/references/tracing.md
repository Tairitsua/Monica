# Call-chain tracing

`AddChainTracing()` (package `Monica.ChainTracing`, zero external NuGet dependencies) registers request and operation call-chain tracing; integrations are opt-in. Response disclosure is controlled by the shared [application debug policy](../../monica-infra-hosting/references/debug-mode.md) (`Application:DebugMode`, default `false`).

## Register HTTP operation, execution, and EF Core tracing

```csharp
monica.ConfigureApplication(options => options.DebugMode = true);
monica.AddChainTracing(options =>
    {
        options.ServiceName = "orders-api";
        options.ServiceVersion = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    })
    .UseEndpointTracing()
    .UseExecutionTracing()
    .UseEntityFrameworkCoreTracing();
```

- **`UseEndpointTracing()`** records admitted application HTTP operations. Envelopes carry a trace identifier. Debug mode includes the chain on normal and exception responses. A streamed response completes its trace when enumeration and writing finish. The default maximum depth is 50 and the maximum node count is 1,000.
- **`UseExecutionTracing()`:** traces execution-pipeline operations with `IsBusinessOperation = true` (including event handlers and jobs). Diagnostic failure status never requests transaction rollback.
- **`UseEntityFrameworkCoreTracing()` (package `Monica.Repository`):** attaches host-owned EF Core interceptors automatically across `AddDbContext`, `AddDbContextFactory`, pooled contexts, and Monica repositories. For manual/sharding `DbContextOptionsBuilder` instances outside EF DI, call `optionsBuilder.UseChainTracing(hostServices)` (`Monica.Repository.ChainTracing.Extensions`). Omit on migration/design-time hosts.
- **Parent requirement:** database tracing requires an active HTTP operation, execution, or explicit `IChainTracing.BeginScope(...)` parent—unowned background polling (such as outbox scans) is skipped rather than creating root chains.

## Reading database and remote chain nodes

Database leaves attach a `database` payload with `phase` (`connection.open`, `command.execute`, or `reader.consume`), `contextType`, `connectionId`, `executionCount`, `pendingCount` (nonzero indicates incomplete capture), `totalDurationMs`, `maxDurationMs`, and `windowDurationMs`.

- Repeated commands within the same parent/phase/context/connection/SQL shape aggregate via `repeatCount` without capturing parameter values. Overlapping calls can make `totalDurationMs` exceed `windowDurationMs`—never subtract summed node durations from request time.
- **Remote merging:** call `IChainTracing.MergeRemoteChain(traceId, remoteResult)` to attach returned remote chains inside a scoped `remote` node. Failed nodes reference `exceptionId` inside their own document's `metadata.diagnostics.exceptions` catalog (see [exception diagnostics](../../monica-infra-execution/references/exception-diagnostics.md)).
- When `DebugMode = false`, the trace identifier stays public while `metadata.chain` and SQL text are stripped.
