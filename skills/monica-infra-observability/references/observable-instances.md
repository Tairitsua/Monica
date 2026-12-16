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

- Clearing filters resets only the URL query. Viewers can reset even an empty result set. Clearing retained history is a separate, permission-gated action. Confirm against the frozen registration shown in the dialog. A replacement with the same instance ID has a different registration identity.
- Registration date and time filters use the deployment clock displayed by the workbench. Changing the date preserves the time of day.
- Current mapped health (`Warning`/`Error`/`Critical` vs `Information`/`Debug`/`Trace`) is distinct from retained exceptions—a recovered tracker can still hold historical exceptions, and an empty ledger does not prove zero lifetime exceptions.
- The monitor is diagnostic evidence, not a readiness probe. Stack traces use `$monica-ui-components` (`references/stack-trace.md`).
