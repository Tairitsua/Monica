# Health checks

Register `monica.AddHealthCheck()` inside `builder.AddMonica(...)`. Web hosts expose anonymous readiness (`/health`) and liveness (`/alive`) probes by default. Configure distinct absolute paths other than `/` with `ReadinessPath` and `LivenessPath`. Disable either route with `EnableReadinessEndpoint` or `EnableLivenessEndpoint` when the host supplies its own.

## Endpoints, tags, and programmatic snapshots

The built-in `monica.self` check reports process responsiveness and carries both `ready` and `live` tags. Tag dependency checks for the probes they should affect. An `Unhealthy` check makes its probe return HTTP 503. Both `Healthy` and `Degraded` return HTTP 200.

Both scoped diagnostic facades (`HealthCheckFacade` and `RoleHealthFacade`) require `HealthCheck.View`. The two anonymous probes are independent of this permission. Inject `HealthCheckFacade` and call `GetSnapshotAsync(HealthCheckScope.Readiness, ct)` for readiness. Other scopes are `Liveness` and `All` (default). A successful result means the query completed. Inspect the snapshot for health status.

## Role readiness and companion UI

`monica.application.roles` contributes to readiness only. Under `Auto` or `IsolateAll`, a degraded or isolated optional role with a healthy sibling makes this check `Degraded`. It becomes `Unhealthy` if a required role faults, `FailFast` has a quarantined role, or the host has active roles and none is `Healthy` or `Degraded`.

An isolated optional role's own readiness check reports `Degraded`. A running optional role's `Unhealthy` probe becomes `Degraded` only if the host has multiple active roles and `Application:RoleFaultPolicy:CapOptionalRoleHealthChecksAtDegraded` is enabled. Only `Auto` enables this by default. With `IsolateAll` defaults the failing probe makes readiness return HTTP 503 even with a healthy sibling. See [application model](../../monica-infra-hosting/references/application-model.md).

`monica.AddHealthCheckUI()` adds `/health-checks` (10-second refresh by default, `?entry=<name>`) and `/health-checks/roles` for placement and policy diagnostics. Both require `HealthCheck.View`. See $monica-infra-ui (`references/shell-and-access.md`).
