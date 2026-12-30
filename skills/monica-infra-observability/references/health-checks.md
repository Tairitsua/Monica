# Health checks

Register `monica.AddHealthCheck()` inside `builder.AddMonica(...)`. Web hosts expose anonymous readiness (`/health`) and liveness (`/alive`) probes by default. Configure distinct absolute paths other than `/` with `ReadinessPath` and `LivenessPath`. Disable either route with `EnableReadinessEndpoint` or `EnableLivenessEndpoint` when the host supplies its own.

## Endpoints, tags, and programmatic snapshots

The built-in `monica.self` check reports process responsiveness and carries both `ready` and `live` tags. Tag dependency checks for the probes they should affect. An `Unhealthy` check makes its probe return HTTP 503. Both `Healthy` and `Degraded` return HTTP 200.

Both scoped diagnostic facades (`HealthCheckFacade` and `RoleHealthFacade`) require `HealthCheck.View`. The two anonymous probes are independent of this permission. Inject `HealthCheckFacade` and call `GetSnapshotAsync(HealthCheckScope.Readiness, ct)` for readiness. Other scopes are `Liveness` and `All` (default). A successful result means the query completed. Inspect the snapshot for health status.

## Role readiness and companion UI

Only checks tagged `ready` determine readiness. With `AddApplicationModel()`, Monica uses the typed check and registration owner to filter out readiness checks belonging to roles assigned elsewhere. Active checks keep their native failure status and timeout. Tag a check `live` only if it also determines whether the process should survive.

`monica.AddHealthCheckUI()` adds `/runtime/health` and `/runtime/roles`. Both require `HealthCheck.View`. The host page and `HealthCheckFacade.GetSnapshotAsync` execute checks. The role page and `RoleHealthFacade.GetSnapshotAsync` read two separate sources without executing a check.

- **Current health** summarizes the resources each local role owns. Compare the number reporting health with the total in the module snapshots. See [role placement and coverage](../../monica-infra-hosting/references/application-model.md#startup-validation-and-role-health).
- **Last readiness probe** shows the last actual readiness endpoint response, its time and named check results. An instance with no response shows “Not probed”. The page marks responses older than five minutes at capture as stale. Pausing freezes that comparison. Only a fresh response with a matching role attribution can indicate disagreement with local resource health. An old result says nothing about the current freshness of a dependency.

For passive cross-host inspection see `$monica-infra-coordination` → `references/service-discovery-workbench.md#replica-diagnostics`. The endpoint writer records the actual HTTP status in `ReadinessProbeSnapshot.StatusCode`. The shared probe records and `IReadinessProbeSource` live in `Monica.Core.ApplicationRoles`. An unmapped endpoint differs from one with no sample. Liveness requests and dashboard reads do not update the readiness sample.

The host page projects enabled endpoint responses from one run. Select a failing check to preview each response if only that check recovered. The simulation changes no registration or probe. An observe-only failure can coexist with two HTTP 200 responses. Durations can overlap. An exact check name in a recent readiness response can link to its role.

Open `/runtime/roles?role=flight` to inspect a role and follow authorized links to [its local runtime instances](observable-instances.md#console-links).

Use the host page to run a fresh check. A liveness request or programmatic check leaves the last readiness response unchanged. Without an application model, use the host page directly.
