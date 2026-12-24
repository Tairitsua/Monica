# Startup seeders

`monica.AddSeeder()` (package `Monica.JobScheduler`, namespace `Monica.JobScheduler.Seeder.Abstractions` for `ISeeder`) discovers concrete `ISeeder` implementations, validates their dependency graph, registers eligible seeders as transient services, and starts scheduling **after** the Generic Host publishes `ApplicationStarted`. HostedService and HealthCheck dependencies are registered automatically.

The Seeder workbench and `SeederFacade.GetSnapshotAsync()` require `Seeder.View`. Grant `Seeder.Execute` separately for manual runs and their eligible prerequisites. Resolve the facade inside the caller scope. Startup admission and the internal executor retain their own lifecycle rules.

## Declare and order seeders

Implement `ISeeder.SeedAsync` directly. Inject `ILogger<TSeeder>` only if the seeder logs.

```csharp
using Microsoft.Extensions.Logging;
using Monica.JobScheduler.Seeder.Abstractions;
using Monica.JobScheduler.Seeder.Annotations;

[SeederPolicy(MaxAttempts = 3)]
public sealed class SeederDefaultOrders(ILogger<SeederDefaultOrders> logger) : ISeeder
{
    public Task SeedAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Seeding default orders");
        return Task.CompletedTask;
    }
}
```

- Declare prerequisites with `[SeederDependsOn<SeederPrerequisite>]`. Missing dependencies and cycles fail graph validation even when a branch is not scheduled.
- `[SeederPolicy]` overrides `ExecutionMode`, `Criticality`, `FailureBehavior`, and `MaxAttempts`. Defaults are concurrent execution, required criticality, continue-and-record after exhausted attempts, and `1` attempt. Retry only idempotent work.
- `ModuleSeederOption.MaxConcurrency` defaults to `Environment.ProcessorCount`; an exclusive seeder always runs alone.
- Seeders default to an automatic UnitOfWork when registered. Place any `ExecutionTransactionAttribute` override on the concrete `SeedAsync` method.

## Activation, batch failures and explicit runs

- **Automatic vs Manual vs Disabled:** with `AddApplicationModel()`, role placement and `BackgroundRole` determine ownership; standalone hosts follow `Application:AutonomousWork` (default `true`). Automatic seeders run after `ApplicationStarted`, Manual seeders stay `Held` until explicitly invoked, and Disabled definitions receive no executable registration.
- **`[ProcessLocal]` boundary:** reserved strictly for finite in-memory initialization needed by passive behavior. Read-only input access is permitted; shared writes, event publication, locks, queue claims, and service advertisement are prohibited. A `[ProcessLocal]` initializer may run automatically in a Manual host, but it cannot trigger a Manual or Disabled prerequisite.
- **First initialization** gates readiness only for automatic Required seeders. An Optional prerequisite still blocks a Required dependent until it succeeds. A held automatic Required target remains unready until the target itself initializes.
- **Exhausted attempts** affect the current seeder. `FailFast` cancels remaining work for that role in this batch. Without an owner it aborts the batch. Other roles continue unless a prerequisite is missing.
- **Explicit execution:** `ISeederExecutor.RunAsync(fullSeederTypeName, ct)` and `SeederFacade.RunAsync(...)` run the selected target and only its unsatisfied eligible prerequisites (selecting an already-succeeded target intentionally reruns it; any Disabled dependency rejects the request). Only one batch runs at a time, and requests before startup scheduling finishes fail admission.

## Readiness and operator workbench

- **`monica.seeder` readiness check** reports `Unhealthy` for unmet automatic Required initialization. Otherwise a latest Failed, Blocked or Cancelled outcome reports `Degraded`, including manual runs and failed refreshes. Retrying a target never adds startup requirements.
- The passive resource view reads the existing state of each registered Seeder. Held or disabled Seeders have no health evidence. A required automatic Seeder with no successful initialization reports an unsuccessful run as unhealthy. After successful initialization a failed refresh reports degraded. Failed attempts log the same `InstanceId` across retries and reruns of one registration.
- **Dependent APIs** can check `ISeederState.IsInitialized(typeof(RequiredInitializer))` without starting work. Success persists for this process across reruns. Keep the old value usable until a refresh succeeds. Coordinate destructive changes in application code. Inspect `Status` for the latest outcome.
- **Host diagnostics:** `SeederFacade.GetSnapshotAsync()` returns current-process status, activation reasons, dependency blocks, and cumulative attempt history (seeder state is process-local, not a durable queue).
- **Operator UI:** `monica.AddSeederUI()` (package `Monica.JobScheduler.UI`) exposes `/seeders` (requires `UseMonica()` / `MapMonica()`, requires `Seeder.View`). **Run with prerequisites** previews unsatisfied prerequisites before confirmation; `CompletedWithFailures` can reflect retained failures from earlier runs in the same process.
