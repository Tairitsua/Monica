# Hosted services

Use `monica.AddHostedService()` inside `builder.AddMonica(...)` when background workers need Monica lifecycle observation, checkpoints, health history, and metrics. For application Building Block naming, queue ownership, and templates, see `$monica-application-building-blocks` (`references/templates/hosted-service.md`).

## Registration and activation ownership

- Derive workers from `MoHostedService` or `MoBackgroundService` and register the concrete type in DI, forwarding the same singleton to `services.AddHostedService(sp => sp.GetRequiredService<BackgroundServiceMonitor>())` whenever other services also inject it (separate registrations cause observed state and runtime behavior to diverge).
- Pass `ILogger<TWorker>` to the base constructor for lifecycle diagnostics. Use the protected read-only `Logger` in worker methods to share that category.
- **Activation gate:** the [application model](application-model.md) (or Core's standalone policy) governs activation. With `Application:AutonomousWork = false`, product background services stay `Held` before construction; ineligible owners stay `Disabled`. Register product services before or during Monica composition so they pass the gate. Call `ModuleDiagnosticsFacade.GetResourceActivationsAsync()` with `ModuleSystem.View` to inspect why a resource is held or disabled.
- `[ProcessLocal]` is restricted to finite in-memory initialization and cannot authorize continuous loops or external mutations.

## Fault handling, transactions, and shutdown diagnostics

- **Defaults:** `DefaultMaxHistorySize` is `100`, heartbeat interval is `1 min`, and `FailFastOnStartupError` defaults to `false` for unowned services (role-owned workers follow the role startup fault policy).
- **Runtime faults** in `ExecuteBackgroundAsync` record `Faulted` and stop the heartbeat. This includes an unhandled `OperationCanceledException` before shutdown. Cancellation during shutdown, including while a stopping hook runs, ends quietly.
- **Role ownership** determines the wider impact. A worker without a role leaves the host running. A role-owned worker degrades its role by default. Add `[RoleCriticalResource]` (`Monica.Core.ApplicationRoles`) if losing that loop must quarantine the role.
- **Transaction defaults:** scoped work items (`ExecuteWorkItemAsync`) default to `Automatic` UnitOfWork (place `[ExecutionTransaction]` on the concrete work method; see [transactions](../../monica-infra-persistence/references/transactions.md)); start/stop lifecycle hooks default to `None`.
- **Stuck workers / shutdown:** query `IMoHostedServiceRegistry.GetServices<T>()` and `GetUnhealthyServices()`. A worker stuck in `Stopping` indicates its stopping hook or `ExecuteBackgroundAsync` is not honoring cancellation. Always await `StopAsync` before disposal.
