# Observable instance evidence

Grant `ObservableInstance.View` for the monitor and instance, history, exception and statistics reads. Clearing recorded history requires `ObservableInstance.ClearHistory`. The scoped facade and optional monitor endpoints enforce each permission. Publishing observations through the runtime service needs no operator grant. Inventory queries return detached `ObservableInstanceSummary` rows and history queries return `ObservableStateEntrySnapshot` records. Keep live trackers inside the runtime registry.

Register `monica.AddObservableInstance()` inside `builder.AddMonica(...)` when an application object needs a host-owned state tracker and bounded diagnostic history (`DefaultMaxHistorySize` defaults to `100`).

## Register trackers and capture snapshots

```csharp
var registry = host.Services.GetRequiredService<IObservableInstanceRegistry>();
var tracker = registry.Register("import/customer-feed", registration =>
{
    registration.InstanceName = "Customer feed import";
    registration.GroupId = "Imports";
    registration.MaxHistorySize = 200;
    registration.DefaultLogLevel = LogLevel.Information;
});
tracker.RecordState("Import checkpoint reached", new { Batch = 42, Accepted = 120 });
var captured = tracker.CaptureSnapshot(cancellationToken);
```

- **Strong retention:** the registry strongly retains registered trackers (they are not GC-collected automatically). Choose unique IDs and map enum states with `SetInformationStates` / `SetWarningStates` / etc.
- **Counter semantics:** `RecordState` records both state changes and message/exception entries, so `TotalStateChanges` counts all lifetime recorded entries and `StateChangedAt` is the last record timestamp.
- **Detached snapshots & clearing:** `CaptureSnapshot` and `ObservableInstanceFacade.CaptureAsync` serialize state and exceptions into detached text (reporting serializer faults via `CaptureError`). Pass `ObservableInstanceSnapshot.Identity` (which includes registration generation) to `ClearInstanceHistoryAsync` to reject stale commands against a replaced registration. Clearing or eviction removes retained history only, preserving current state and lifetime counters.

## Observable instance workbench

`monica.AddObservableInstanceUI()` (package `Monica.Core.UI`) exposes `/observable-instance-monitor` (inventory and retention horizon) and `/observable-instance-monitor/exceptions` (retained exception ledger, highlighting correlated bursts from ≥2 trackers within 30 s) on Console. `AddUIShell()` is optional. The page checks the configured permissions with either layout (`$monica-infra-ui`, `references/shell-and-access.md`).

- `/observable-instance-monitor/instances` and `/observable-instance-monitor/groups` open the registry (`section=registry`, plus `grouping=group` for groups) under the application base path.
- A refresh that adds the first tracker enables keyboard and pointer input without a reload. Selecting a chart point opens `inspect` with the available `tab` and `seq` in a new history entry. Brushing the exception chart replaces `from` and `to` (Unix milliseconds) together and preserves the other filters.
- Viewers can reset filters even on empty results. Clearing history requires separate permission and confirmation against the frozen registration identity.
- Registration filters use deployment time. Changing the date preserves time of day.
- `ObservableInstanceViewModel.IsUnhealthy` derives from `CurrentLogLevel` (state mapping or default). `Warning`/`Error`/`Critical` mean unhealthy. Missing or `None` levels mean unknown. An explicit entry level affects only that record. Recovered trackers can retain exceptions.
- For diagnostics only. Stack traces use `$monica-ui-components` (`references/stack-trace.md`).

## Embedding observable diagnostics

- `ObservableInstanceFilterPanel.OnFilterChanged` fires after each edit or reset. Pass filtered rows to `ObservableInstanceTable`. `OnRowClick` requests inspection. `OnClearHistory` delegates confirmation and authorization to the caller.
- Use `MoDialogs.Open` with `ObservableInstanceDetailDialog` for live history (latest 100) or `ObservableSnapshotDialog` for detached evidence. Set `InitialSection` and `SelectedSequence` to reveal a retained record.
- `ObservableInstanceDisplayMapping.GetHealthStateRole` and `GetLogLevelRole` return `MoVisualRole`. Use `ToCssClass()` for Console styling.
