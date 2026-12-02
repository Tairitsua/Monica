# Health checks

Register `monica.AddHealthCheck(...)` inside `builder.AddMonica(...)` to wire ASP.NET Core health checks, sanitized `HealthCheckFacade`, and default anonymous `/health` (readiness) and `/alive` (liveness) endpoints on Web hosts:

```csharp
builder.AddMonica(monica =>
{
    monica.AddHealthCheck(options =>
    {
        options.ReadinessPath = "/health";
        options.LivenessPath = "/alive";
    });
});
```

## Endpoints, tags, and programmatic snapshots

- **Built-in self check:** `monica.self` carries both ready and live tags and verifies process responsiveness only—register dependency checks with matching tags when readiness must reflect databases or brokers.
- **HTTP mapping:** Healthy and Degraded return HTTP `200`; Unhealthy returns HTTP `503`. Paths must be distinct absolute paths other than `/` (disable via `Enable*Endpoint` if the host owns probe routes).
- **Facade queries:** inject `HealthCheckFacade` and call `GetSnapshotAsync(HealthCheckScope.Readiness | Liveness | All, ct)`. A successful `Result<HealthCheckSnapshot>` means the query ran, not that all checks are healthy.

## Role readiness and companion UI

- **Application model integration:** `monica.application.roles` reflects assigned roles on readiness (leaving liveness independent). Under `Auto`/`IsolateAll`, optional role degradation or isolation with a healthy sibling returns `200 Degraded`; a faulted required role, total loss, or any quarantined role under `FailFast` returns `503 Unhealthy`. `Application:RoleFaultPolicy:CapOptionalRoleHealthChecksAtDegraded` defaults on in `Auto` mode. See [application model](../../monica-infra-hosting/references/application-model.md).
- **Dashboard (`AddHealthCheckUI()`):** exposes `/health-checks` (polling every 10 s by default, `?entry=<name>`) and `/health-checks/roles` (local role placement, policy, and candidate validation) under the host's shell access policy (`$monica-infra-ui`, `references/shell-and-access.md`). For module graphs or hosted-service histories, use [host composition](../../monica-infra-hosting/references/host-composition.md) and [hosted services](../../monica-infra-hosting/references/hosted-services.md).
