# Memory analysis

Heap diagnostics run in `Monica.Profiling`. Reference `Monica.Profiling.UI` in hosts that expose the memory analysis workbench.

Use the memory analysis page to read the current instance's process footprint and the latest completed garbage collection. It reads on open and on explicit refresh. Use [runtime metrics](metrics.md) for time-series history.

## Registration

```csharp
builder.AddMonica(monica =>
{
    monica.AddMemoryDiagnosticsUI();
});
```

`AddMemoryDiagnosticsUI()` registers `/memory` under Diagnostics and requires Memory Diagnostics, Localization and UI Console. Add `AddUIShell()` for shared navigation. Reads occur only when the page opens or the user refreshes. For Web host setup and operational access, read Shell and access in `$monica-infra-ui` (`references/shell-and-access.md`).

For backend use, register `monica.AddMemoryDiagnostics()` and resolve the scoped `MemoryDiagnosticsFacade`. Grant `MemoryAnalysis.View` for sensitive process diagnostics in the facade and workbench. Call `GetCurrentSnapshotAsync()` and check the `Result<MemorySnapshot>` before reading its data. Each call reads the current process and returns an independent snapshot. It does not induce a GC, require an exporter or keep previous readings.

## Read the snapshot

- `CapturedAt` is the UTC snapshot read time. The runtime does not supply the completion timestamp with this report.
- `ProcessId` identifies the process in its own host or container PID namespace. `LargeObjectThresholdBytes` is the runtime’s effective allocation threshold when reported.
- Working set is resident process memory. `TotalManagedMemory` is the runtime's current estimate of managed memory. The lifetime collection counts and runtime GC options describe the current process.
- `LastCollection` is null until the runtime reports a completed GC. Its heap size, committed bytes, fragmentation, promotion and generation details belong to that collection. These values are independent of the current working set and managed memory reading.
- `PauseDuration` is the longest pause reported for that collection. `PauseTimePercentage` is the runtime-reported pause share. Per-generation `CollectedBytes` is the signed difference between before and after sizes. It is not an exact reclaimed-object measurement.
## Compare and inspect readings

Use `/memory?phase=before` or `/memory?phase=compare` to inspect the same collection. The default shows the post-GC heap. A comparison requires a complete generation report consistent with the post-GC totals. The fragmentation rate uses each phase's heap size. An empty heap has no rate. The two views share a capacity scale. Only the post-GC report includes committed reserve.

Select fragmented bytes (default), heap size (`measure=heap`) or occupied bytes (`measure=occupied`). The cumulative breakdown and generation rows show after minus before. Raw `CollectedBytes` uses the opposite sign. Neither value measures exact allocations or promotions. Open a generation for exact bytes, including amounts too small to occupy a cell.

Refresh on demand to compare working set, estimated managed memory, and GC index with the page session baseline. Pin the current reading as a new baseline or clear the comparison. A failed refresh keeps the last successful snapshot and read time. Reloading the page starts a new comparison session.

The workbench flags load at 85% of the runtime's high-memory threshold and flags a breach at the threshold itself. A fragmentation signal requires both 20% post-GC fragmentation and 16 MiB of fragmented heap (8 MiB for one generation). A longest pause of at least 100 ms or a running pause share of at least 5% triggers the pause signal. The object counts highlight at 100 pending finalizers or 50 pinned objects.

Open a measurement or use **Raw evidence** for exact values and a copyable JSON snapshot. The URL holds the selected evidence and tab. Reloading reads a new snapshot and restores the selection when the evidence is available.

Use the .NET [GC dump tool](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-gcdump) or [trace tool](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-trace) for explicit heap and allocation investigations. Use the recorded PID from the same PID namespace. The host environment owns permissions, tool availability and output handling.
