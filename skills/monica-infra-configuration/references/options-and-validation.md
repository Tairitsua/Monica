# Configuration ownership and validation

`ConfigurationKind.Managed` is the default for store-backed runtime settings; select `ConfigurationKind.Startup` explicitly for deployment-owned construction inputs. Both share the same schema, binder, portable constraints, pure object rules, and sensitivity annotations.

## Startup vs Managed ownership

- **Startup owners** require an explicit section path, force `RequiresRestart`, validate eagerly, and have no managed document, mutation, history, or unified-version capture.
- **Role-scoped Startup:** under `AddApplicationModel()`, declare `[Configuration("Reporting", Kind = ConfigurationKind.Startup, RequiredByRoles = ["ordering.reporting"])]` so preflight binds and validates only when a listed role is assigned locally. Read role-scoped options inside the owning active registration or later (never in top-level bootstrap before placement freezes). Accessing an unassigned (`NotRequiredOnHost`) or isolated (`Faulted`) definition throws `StartupConfigurationUnavailableException`; see [startup fault policy](../../monica-infra-hosting/references/application-model.md#startup-fault-policy).
- **Switching Managed to Startup:** reads ignore the old managed document without deleting historical audit rows; attempts to mutate or roll back a Startup target fail.
- **`Application:DebugMode`:** owned by Core's [shared debug policy](../../monica-infra-hosting/references/debug-mode.md). Managed definitions overlapping that key are rejected.

## Declare options and pure rules

Register `AddConfiguration(plan)` from [bootstrap and stores](bootstrap-and-stores.md), then annotate a concrete closed class (which must expose a public parameterless constructor) with `[Configuration]`:

```csharp
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;

[Configuration("Orders", DefinitionKey = "orders",
    ReloadBehavior = ConfigurationReloadBehavior.RequiresRestart)]
public sealed class OptionsOrders : IValidatableObject
{
    [ConfigurationKeyName("minimum"), Range(1, 1000)]
    public int MinimumBatchSize { get; set; } = 10;

    [ConfigurationKeyName("maximum"), Range(1, 1000)]
    public int MaximumBatchSize { get; set; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MinimumBatchSize > MaximumBatchSize)
        {
            yield return new ValidationResult(
                "Minimum batch size must not exceed maximum batch size.",
                [nameof(MinimumBatchSize), nameof(MaximumBatchSize)]);
        }
    }
}
```

Key declaration and rule traps:
- **Section vs DefinitionKey vs aliases:** `Orders` is the binding section; `DefinitionKey` (`orders`, defaulting to CLR full name) identifies the definition in `ConfigurationFacade` calls. Configuration keys and logical paths use aliases (`minimum`), whereas `ValidationResult.MemberNames` must return immediate **CLR property names** (`nameof(MinimumBatchSize)`). Unknown member names cause a contract fault.
- **Pure rules only:** `IValidatableObject.Validate` runs synchronously with a value-only `ValidationContext` (no DI, no I/O). Supported portable attributes are `Required`, `Range`, `RegularExpression`, `MaxLength`, `MinLength`, `StringLength`, and enum allowed values; custom `ValidationAttribute` types are rejected during scanning.
- **Sensitive values:** mark sensitive fields with `[OptionSetting]`; keep rule error messages value-free. Workbench preflight retains the original rule message. Runtime and Startup diagnostics suppress sensitive object-rule messages, including failures attached to an ordinary sibling.
- **Binding shape:** provider precedence preserves explicit `null` and empty containers (a higher empty/null container clears lower descendants).

## Validation coverage and runtime policies

Never infer validity from `IssueCount == 0` alone—inspect coverage and scope together:

| Value | Meaning |
| --- | --- |
| `Complete` | Both portable rules and locally owned `IValidatableObject` rules ran (result may still be invalid). |
| `SchemaOnly` | Only a fragment or portable schema ran; zero issues does **not** prove whole-object validity. |
| `Failed` | A structural, binding, contract, or execution fault prevented validation. |
| `IsSchemaValid` vs `IsValid` | `IsSchemaValid` allows `SchemaOnly` or failing object rules; `IsValid` requires `Complete` coverage with zero issues. |

Remote authority: a published `PortableOnly` contract can reach `Complete` without the local options assembly; `ObjectCode` or `Unknown` remote metadata stays `SchemaOnly` without a local descriptor and cannot authorize writes or rollbacks.

`ModuleConfigurationOption.RuntimeValidationBehavior` defaults to `DiagnosticOnly`:

| Boundary | `DiagnosticOnly` | `FailFast` |
| --- | --- | --- |
| Automatic first seed has ordinary rule failures | Persists materialized seed with warning | Rejects before creating document |
| Manual missing document | Requires complete valid local fallback (fails otherwise) | Same |
| Existing stored values are invalid | Reports failure without rewriting document | Rejects startup without rewriting |
| Actual default options invalid after `Configure`/`PostConfigure` | Records failed attempt and allows resolution | Records attempt and throws `OptionsValidationException` |
| Binding, contract, or rule execution exception | Fatal (`ConfigurationValidationExecutionException`) | Fatal |

Duplicate resolved section paths fail by default unless explicitly relaxed. Use `RequiresRestart` or `StaticAfterStartup` when consumers cache values (e.g. `IOptions<T>`); `OnlineReloadable` requires consumers using `IOptionsMonitor<T>` / `IOptionsSnapshot<T>` to handle live changes.

## Source reports vs observed attempts and instance validation

- **Source report:** `ConfigurationFacade.GetRuntimeValidationReportAsync()` validates the current effective configuration stack (cached until reload). It does **not** run consumer `Configure`/`PostConfigure` callbacks or resolve options.
- **Observed default-options attempt:** `ConfigurationFacade.GetOptionsValidationReportAsync(definitionKey)` returns the latest observed default-options creation attempt (`null` means **unobserved**, not valid). Named options other than the default are not observed.
- **Validate a supplied instance:** inject `IConfigurationOptionsInstanceValidationService` to validate an exact locally discovered options object synchronously without touching the observer cache or authorizing persistence:

```csharp
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;

public sealed class OrdersStartupGate(
    IOptions<OptionsOrders> options,
    IConfigurationOptionsInstanceValidationService validation)
{
    public void EnsureValid()
    {
        var report = validation.Validate(options.Value);
        if (!report.IsValid)
        {
            throw new OptionsValidationException(
                Options.DefaultName,
                typeof(OptionsOrders),
                report.Issues.Select(issue => issue.Problem));
        }
    }
}
```
