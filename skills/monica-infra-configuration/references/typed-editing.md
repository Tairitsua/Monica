# Edit one Managed options type

Inject scoped `Monica.Core.Configuration.IOptionsEditor<T>` into a dedicated screen or application service. The host registers [a write target](bootstrap-and-stores.md) with `AddConfiguration(plan)`. Each local Managed definition gets an editor automatically. Startup types remain frozen. Continue using `IOptions<T>` or `IOptionsMonitor<T>` for normal runtime reads.

## Review and save a form

Open the [OptionsOrders](options-and-validation.md) form with a detached draft. Submit only changed properties.

```csharp
using Monica.Core.Configuration;

var original = await editor.ReadAsync(ct);
// Keep original.Revision until the operator confirms the new minimum.
var result = await editor.UpdateAsync(original.Revision,
    edit => edit.Set(options => options.MinimumBatchSize, newMinimum),
    "Adjust the order batch minimum", ct);
```

`ReadAsync` returns a detached candidate bound from the current target and the host's other inputs. Defaults and environment overrides can affect that candidate. The running instance may still use a previous value. Automatic snapshot capture is part of the commit. Monica then attempts runtime reload and notification independently of request cancellation. Check post-commit warnings before retrying a command. The revision identifies the definition and observed Store version. On `Conflict`, reload and let the operator review the new values. Do not attach a freshly read revision to a stale form.

`Set` and `Remove` address property chains and honor configuration aliases. Removing an override allows inherited inputs to take effect. Setting an object or collection replaces that subtree, including any hidden fields. Keep credentials out of the form model and omit unchanged secrets. Use `UpdateItem` for one or more fields of a keyed item. `UpsertItem` replaces an entire item and `RemoveItem` removes it. All list edits require a stable property marked `[OptionSetting(IsListItemKey = true)]`.

## Compute an unattended change

```csharp
var result = await editor.UpdateAsync(edit =>
{
    foreach (var airport in pending)
        edit.AddIfMissing(options => options.Airports, airport);
}, "Add missing airport defaults", ct);
```

The synchronous callback runs at most once. Recompute from `edit.Value`. Only staged changes are submitted, using that snapshot's revision. A race returns `Conflict`. An empty edit returns `Unchanged` without creating history. Check `Issues` after validation failures. For `Applied`, inspect [`Impact`](runtime-changes.md#review-write-impact) and `Warnings` independently. `Unchanged`, conflicts, rejected edits and forbidden writes have no committed impact (`null`). Never repeat a committed write to repair a refresh failure.

## Supply access and attribution

Reads require `Configuration.View` and throw `UnauthorizedAccessException` on denial. Updates require both `Configuration.View` and `Configuration.Edit` and return `Forbidden` on denial. The server withholds sensitive fields without `Configuration.ViewSensitive`. Apply module-specific permissions as well. Create a scope per operation in a singleton. Trusted background entry points may establish a service principal with `CallerPrincipalScope.Use`. Outside that scope the authenticated interactive or HTTP caller supplies the identity. An absent caller never confers service permissions. See [runtime changes](runtime-changes.md) for attribution and rollback.

## Let a module own its settings

The editor, registration extension and configuration attributes ship in `Monica.Core`. The attributes retain their `Monica.Configuration.Annotations` namespace. Declare a concrete `[Configuration]` type with a stable definition key and `[ExcludeFromBusinessTypeDiscovery]` for opt-in activation. Call `context.DeclareManagedSettings<T>()` from the module's `ConfigureServices` only when editing is enabled. The host supplies the managed configuration provider or its own matching editor and runtime options binding. An active declaration without an editor fails at startup. A discovered and explicitly declared type registers once.

A host can group module-owned settings for export or versioning at registration time. For example, `monica.AddConfiguration(plan, options => options.SetCategory<OptionsKafkaClusters>("SYS"))` assigns a category when Kafka editing is active. The mapping does not enable a module, change the definition key or move stored data. Use the module's concrete type directly.
