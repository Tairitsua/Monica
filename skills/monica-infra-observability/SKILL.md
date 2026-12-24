---
name: monica-infra-observability
description: Configure and consume Monica observable instances, health probes, logging, execution timing, OpenTelemetry signals and exporters, and runtime diagnostics in an application. Use monica-opentelemetry for authoring new module instruments.
---

# Monica observability

Health, logging, execution timing, tracing, and metrics have independent registration and lifecycles; choose the signal that answers the operational question.

| Task | Read |
| --- | --- |
| Inspect current resources, add bounded local exception retention or correlate structured logs | [Observable instances](references/observable-instances.md) |
| Decide whether the host and its dependencies are ready or live | [Health checks](references/health-checks.md) |
| Configure Serilog sinks, request logging, or local log-file inspection | [Logging](references/logging.md) |
| Measure slow or running business operations | [Execution timing](references/execution-timing.md) |
| Trace an application HTTP operation, execution, database query or remote call | [Tracing](references/tracing.md) |
| Inspect standard process, GC, and coordination metrics | [Runtime and lease metrics](references/metrics.md) |
| Export OpenTelemetry signals or inspect exact local series | [OpenTelemetry](references/opentelemetry-metrics.md) |
| Read a current-process memory snapshot and the latest completed GC | [Memory analysis](references/memory-analysis.md) |

For module-graph and worker-state diagnostics, use [hosting](../monica-infra-hosting/SKILL.md); for authoring module instruments, use `$monica-opentelemetry`.
