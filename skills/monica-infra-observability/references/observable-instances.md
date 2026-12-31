# Runtime instances and local exceptions

Resource owners report current lifecycle state, role, progress and health independently of logging. Add the owning modules normally. Register only the readers and collection needed on this host.

```csharp
monica.AddHostedService();
monica.AddExceptionMonitor();
monica.AddObservableInstanceUI();
```

`AddObservableInstanceUI()` includes `AddObservableInstance()` for the scoped `ObservableInstanceFacade`. Use the latter alone for a headless reader. Neither enables retention. `AddExceptionMonitor()` installs a process-local `ILoggerProvider` and `IExceptionMonitor`. It works without a console, Serilog, a trace listener or an external backend.

For cross-replica comparison opt in through Service Discovery. See `$monica-infra-coordination` → `references/service-discovery-workbench.md#replica-diagnostics`. Local history, raw logs and clearing remain process-local. Resource owners should use stable non-sensitive identifiers and short lifecycle state names. Keep explanatory text in `RuntimeResource.Reason` and never place exception messages in `State`.

## Write one native exception log

Let unexpected failures reach the existing delivery, execution or lifecycle boundary. When handling and continuing, pass the exception itself and use stable structured names with the live identity. Never add a scope to every message just to associate errors.

```csharp
logger.LogWarning(ex, "Rejected frame on {ChannelId} ({ChannelInstanceId}), {ByteCount} bytes",
    Pipe.Id, Pipe.InstanceId, bytes.Length);
logger.LogError(ex, "Refresh failed for {InstanceId}", RuntimeInfo.InstanceId);
```

These are separate channel and hosted worker examples. Use the matching one. `ChannelId` is the logical pipeline key and `ChannelInstanceId` is the pipeline registration. A reconnect preserves the registration. A replacement receives a new one. The worker uses its own `InstanceId`. Keep identifiers in the original structured state. A logger category, formatted message or ambient scope does not identify an instance. Missing, conflicting or repeated identity fields cannot grant access. Short-lived operations use `OperationId`, `InvocationId`, `MessageId` or `ExecutionId` for correlation. They never create instance windows. Avoid raw payloads, credentials and personal data in templates, exceptions and current reasons.

## Console links

The `runtime.instances` destination takes an instance ID and registration ID, with optional role, tab and search. The `runtime_capture_resources` framework tool returns current owner-reported facts without exception windows. Match both identifiers to distinguish a replacement from the original observation.

Both routes require `ObservableInstance.View`. Append `?role=flight` to select an exact role.

- `/runtime/instances` opens instances. Use `?section=registry` for the directory or `?section=registry&grouping=group` for groups. Directory filters leave the attention list unchanged. Use `span=60` for a one-hour window instead of the default 15 minutes. The three markers show the last reported progress, exception and heartbeat. A missing marker alone cannot establish a stall. Pair `inspect` (instance ID) with `registration` to reject stale links.
- `/runtime/exceptions` searches retained entries. Unix milliseconds `from` (inclusive) and `to` (exclusive) filter records while totals cover the scope. `?scope=unassigned` opens the separate window.

## Inspect and clear

- Use `ObservableInstance.View` to call `CaptureAsync` for passive summaries and `InspectAsync` with the returned `Identity` for details. Request `includeDetails: true` only for a cross-instance search. A stale registration requires a fresh list. A null `Window` means retention is off.
- `ObservableInstance.ViewUnassigned` protects `GetUnassignedExceptionsAsync` separately. Data channel readers use `DataChannel.View` through the channel facade. Resource IDs are correlation fields, never authorization. The diagnostic stack viewer additionally requires `StackTrace.View`.
- Agent tools use the same authorized read methods as operators. Clearing is a separate operator operation. `ClearInstanceHistoryAsync` requires `ObservableInstance.ClearHistory` and the inspected registration. The channel workbench uses `DataChannel.Manage` for its clear operation. Both remove the same local evidence. An already open snapshot keeps its captured entries. Reopen the same registration to verify the new retained and cleared counts. Current state, progress, retries and external logs are unaffected.
- A singleton `IRuntimeResourceSource` may project already materialized resources. Return a safe synchronous snapshot from memory. Do not probe, activate, run diagnostics or query log history. Use stable unique keys and rotate registration IDs on replacement. Keep last completed work separate from heartbeats and accepted deliveries.

## Coverage and limits

Only accepted Warning, Error and Critical logs with an exception count. Host filters apply before capture. The monitor keeps a bounded template, identifiers, exception text and stack details without holding raw state, scope or exception objects. A process restart discards all windows. The defaults are 10 entries per registration, 256 registration windows plus one unassigned window and 20 detail extractions per second per window. Configure `MaxRetainedPerInstance`, `MaxInstances` and `MaxDetailsPerSecond` in `AddExceptionMonitor`. A full registration budget reports incomplete coverage for new windows. Partial events remain counted and indicate unavailable, truncated or rate-limited detail.

For 5,194 accepted events, capacity 10 and no previous clear, expect 10 retained and 5,184 capacity evictions. After clearing, expect 0 retained, 10 cleared and 5,194 total. Partial details overlap the total. A zero count covers only observed logs. For recovery, compare current state with the last successful business progress and the actual ready probe. Use the configured log backend for longer history.
