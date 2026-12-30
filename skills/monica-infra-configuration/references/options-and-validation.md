# Configuration ownership and validation

Startup and Managed options share annotations, schema, and shape-aware binding. Managed definitions declare editable settings; Startup definitions explicitly select deployment ownership and restart-only consumption.

## Declare options and rules

Register a plan from [bootstrap and stores](bootstrap-and-stores.md). A concrete options class has a public parameterless constructor and uses `[Configuration]`. Discovery analyzes the selected types as one batch. A scan failure or rejected definition conflict prevents publication of the batch. Module authors can rely on the definitions and Managed bindings being registered before the first `PostConfigureServices` callback.

```csharp
using System.ComponentModel.DataAnnotations;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Microsoft.Extensions.Configuration;

[Configuration("Orders", DefinitionKey = "orders",
    ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable)]
public sealed class OptionsOrders : IValidatableObject
{
    [ConfigurationKeyName("minimum"), Range(1, 1000)]
    public int MinimumBatchSize { get; set; } = 10;

    [ConfigurationKeyName("maximum"), Range(1, 1000)]
    public int MaximumBatchSize { get; set; } = 20;

    [OptionSetting(IsSensitive = true)]
    public string? AccessKey { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MinimumBatchSize > MaximumBatchSize)
            yield return new ValidationResult(
                "Minimum batch size must not exceed maximum batch size.",
                [nameof(MinimumBatchSize), nameof(MaximumBatchSize)]);
    }
}
```

`SectionPath` identifies the binding section. `DefinitionKey` identifies Facade operations and defaults to the CLR full name. Logical property paths follow configuration-key aliases; `ValidationResult.MemberNames` use CLR property names. Rules are synchronous, value-only operations.

Section paths must be unique per host. Managed definitions own disjoint subtrees. Use nested properties under `Kafka` or sibling definitions `Kafka:Consumer` and `Kafka:Producer`. Registering `Kafka` alongside `kafka:Consumer` fails. `KafkaBackup` is independent. This parent-child rule excludes Startup definitions and [file mappings](bootstrap-and-stores.md).

Partial reload replaces all values and shapes under the declared path, even for missing or empty documents.

Mark every secret with `[OptionSetting(IsSensitive = true)]`, as shown on `AccessKey`. Unmarked properties are visible to `Configuration.View` callers regardless of their name or content. Mark an object or collection to protect its whole subtree. A marked child also prevents disclosure of the containing JSON while leaving unmarked siblings readable individually. Keep secrets out of dictionary keys and list identifiers because they appear in paths.

`[OptionSetting]` supplies editor labels, description, sensitivity, text semantics, editor hints, reload behavior, and collection semantics. Use `IsListItemKey` on a stable, public scalar property for individually addressable list items. The definition scanner and binder share one scalar rule covering CLR primitives, enums, `string`, `decimal`, `DateTime`, `DateTimeOffset`, `TimeSpan`, `Uri` and `Guid` after unwrapping nullable values. Scalar lists disallow duplicates by default; set `AllowDuplicateListItems` on the collection when repetitions are valid.

## Validate a specific instance

Inject `IConfigurationValidator` from `Monica.Configuration.Abstractions`. It validates the exact supplied object, including properties of nested objects and collection elements. It runs DataAnnotations (including custom `ValidationAttribute` implementations), `IValidatableObject`, enum checks, and collection uniqueness rules.

```csharp
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;

public sealed class OrdersValidation(
    IOptionsMonitor<OptionsOrders> options,
    IConfigurationValidator validator)
{
    public IReadOnlyList<ConfigurationValidationIssue> Validate() =>
        validator.Validate(options.CurrentValue);
}
```

Each issue exposes `Code` (`ConfigurationValidationIssueCode`), `LogicalPath` and optional related `LogicalPaths`, `Parameters` (such as bounds, length, pattern, or property name), and a readable `Message`. Use the code and parameters for application-specific translations. Custom attribute and object-rule messages retain their original content; keep them free of credential values.

## Runtime validation behavior

`ModuleConfigurationOption.RuntimeValidationBehavior` defaults to `DiagnosticOnly`. The Startup activation path checks the bound source values. In `FailFast`, invalid Managed source values reject startup. The module also registers an `IValidateOptions<T>` adapter over the instance validator for the default Managed options name.

- Startup validation (the validate-on-start behavior) runs before Managed projection activation. Host-wide Startup definitions always validate eagerly.
- Validation on reload follows Microsoft Options instance recreation. In FailFast, a newly created default-name instance, including one recreated by `IOptionsMonitor<T>` or a new snapshot scope, must pass the instance validator. A host using additional Microsoft options validations can use the standard `OptionsBuilder<T>.ValidateOnStart()` registration. Monica selects its start/reload behavior with `RuntimeValidationBehavior`; no separate `ValidateOnReload` registration is needed.
- In DiagnosticOnly, ordinary findings on existing Managed values are reported without rewriting the source. Explicit provisioning seeds and Manual temporary values must validate before use. `ConfigurationDiagnosticsFacade.GetRuntimeValidationReportAsync()` binds the current effective configuration and returns a report; use the instance validator to check values changed by `Configure` or `PostConfigure`.
- Declare `RequiresRestart` for settings captured by a consumer until process restart. Declare `OnlineReloadable` only when all relevant consumers observe changes safely. Managed ownership alone gives no such guarantee.
- A Managed class defaults to `Unknown`. Properties inherit the nearest declaration by default. Use `[OptionSetting(ReloadBehavior = ConfigurationReloadBehavior.Unknown)]` to explicitly require review under an online parent. Startup values remain frozen until restart and reject online overrides, including inside collections.
- Configuration publishes the validated definitions once. `IConfigurationDefinitionRegistry` is read-only. Inspect the resolved `node.ReloadBehavior` for an individual declaration and `node.Impact` for the [impact of writing the entire subtree](runtime-changes.md#review-write-impact).

## Validation during edits

The target document and effective aggregate have distinct roles. Edit raw target paths and let the binder combine the candidate target with other host providers. `MonicaConfigurationBinder` preserves explicit null and empty arrays, allowing those shapes to clear lower-priority values. Omitted properties can inherit provider values or CLR defaults.

A preview or apply checks the submitted fragment for invalid paths, types, and unknown or duplicate properties, then validates the bound candidate once per affected local definition. Untouched unknown members already present in the raw document are tolerated. Public reads project to the current schema, and raw patches preserve fields outside the submitted scope. See [runtime changes](runtime-changes.md) for result and concurrency semantics.

## Role-scoped Startup configuration

Under `AddApplicationModel()`, declare `RequiredByRoles = ["ordering.reporting"]` on a Startup definition and read it after placement has frozen (inside the owning active registration or later). Validation failures for an assigned role prevent startup. Accessing an unassigned definition (`NotRequiredOnHost`) raises `StartupConfigurationUnavailableException`. See [startup validation and role health](../../monica-infra-hosting/references/application-model.md#startup-validation-and-role-health).

`Application:DebugMode` belongs to Core's [shared debug policy](../../monica-infra-hosting/references/debug-mode.md).
