# Hosted services

Use `monica.AddHostedService()` inside `builder.AddMonica(...)` when background workers need Monica lifecycle observation, heartbeats and metrics. For application Building Block naming, queue ownership, and templates, see `$monica-application-building-blocks` (`references/templates/hosted-service.md`).

## Registration and activation ownership

- Derive workers from `MoHostedService` or `MoBackgroundService` and register the concrete type in DI, forwarding the same singleton to `services.AddHostedService(sp => sp.GetRequiredService<BackgroundServiceMonitor>())` whenever other services also inject it (separate registrations cause observed state and runtime behavior to diverge).
- Pass `ILogger<TWorker>` to the base constructor for lifecycle diagnostics. Use the protected read-only `Logger` in worker methods to share that category.
- **Activation gate:** the [application model](application-model.md) (or Core's standalone policy) governs activation. With `Application:AutonomousWork = false`, product background services stay `Held` before construction; ineligible owners stay `Disabled`. Register product services before or during Monica composition so they pass the gate. Call `ModuleDiagnosticsFacade.GetResourceActivationsAsync()` with `ModuleSystem.View` to inspect why a resource is held or disabled.
- `[ProcessLocal]` is restricted to finite in-memory initialization and cannot authorize continuous loops or external mutations.

## Fault handling, transactions, and shutdown diagnostics

- The heartbeat interval defaults to one minute. Unhandled startup hook exceptions prevent startup. A hook can explicitly report degraded or faulted state without throwing. Current state survives log filtering and clearing.
- **Runtime faults** in `ExecuteBackgroundAsync` record `Faulted` and stop the heartbeat. This includes an unhandled `OperationCanceledException` before shutdown. Cancellation during shutdown, including while a stopping hook runs, ends quietly.
- Ownership controls deployment. Failures stay with the worker. Protect unsafe operations at their execution boundary. Register a ready check for an actual traffic dependency. For handled errors log the exception once with `{InstanceId}` from `RuntimeInfo.InstanceId`. For optional evidence see `$monica-infra-observability` → `references/observable-instances.md`.
- Scoped work items (`ExecuteWorkItemAsync`) default to `Automatic`. Override [transaction participation](../../monica-infra-persistence/references/transactions.md) with `[ExecutionTransaction]` on the concrete work method. Start and stop hooks default to `Inherit`.
- **Stuck workers / shutdown:** query `IMoHostedServiceRegistry.GetServices<T>()` and `GetUnhealthyServices()`. A worker stuck in `Stopping` indicates its stopping hook or `ExecuteBackgroundAsync` is not honoring cancellation. Always await `StopAsync` before disposal.
