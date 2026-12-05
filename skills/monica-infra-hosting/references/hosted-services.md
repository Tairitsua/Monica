# Hosted services

Use `monica.AddHostedService()` inside `builder.AddMonica(...)` when background workers need Monica lifecycle observation, checkpoints, health history, and metrics. For application Building Block naming, queue ownership, and templates, see `$monica-application-building-block-development` (`references/18-hosted-service-template.md`).

## Registration and activation ownership

- Derive workers from `MoHostedService` or `MoBackgroundService` and register the concrete type in DI, forwarding the same singleton to `services.AddHostedService(sp => sp.GetRequiredService<BackgroundServiceMonitor>())` whenever other services also inject it (separate registrations cause observed state and runtime behavior to diverge).
- **Activation gate:** the [application model](application-model.md) (or Core's standalone policy) governs activation. With `Application:AutonomousWork = false`, product background services stay `Held` before construction; ineligible owners stay `Disabled`. Register product services before or during Monica composition so they pass the gate; inspect `ModuleDiagnosticsFacade.GetResourceActivations()` for held/disabled reasons.
- `[ProcessLocal]` is restricted to finite in-memory initialization and cannot authorize continuous loops or external mutations.

## Fault handling, transactions, and shutdown diagnostics

- **Defaults:** `DefaultMaxHistorySize` is `100`, heartbeat interval is `1 min`, and `FailFastOnStartupError` defaults to `false` for unowned services (role-owned workers follow the role startup fault policy).
- **Runtime faults:** an unhandled `ExecuteBackgroundAsync` exception degrades the owning role; add `[RoleCriticalResource]` (`Monica.Core.ApplicationRoles`) if losing that loop must quarantine the role. Graceful cancellation produces no role fault.
- **Runtime faults without a role binding:** a loop that fails while its service is not stopping records `Faulted`, logs an error, and stops its heartbeat while the host keeps running. This covers unhandled exceptions and cancellations from any token other than the stopping token, such as an `HttpClient` timeout; cancellation during a graceful stop stays quiet. A normal return is not interpreted, so finite startup work records its own final state first.
- **Transaction defaults:** scoped work items (`ExecuteWorkItemAsync`) default to `Automatic` UnitOfWork (place `[ExecutionTransaction]` on the concrete work method; see [transactions](../../monica-infra-persistence/references/transactions.md)); start/stop lifecycle hooks default to `None`.
- **Stuck workers / shutdown:** query `IMoHostedServiceRegistry.GetServices<T>()` and `GetUnhealthyServices()`. A worker stuck in `Stopping` indicates its stopping hook or `ExecuteBackgroundAsync` is not honoring cancellation. Always await `StopAsync` before disposal.
