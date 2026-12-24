---
name: monica-troubleshooting
description: Diagnose Monica startup failures, missing routes, Blazor 404s or inactive pages, failed saves, delivery faults, configuration errors, and missing runtime signals. Use when a failure needs symptom-based routing to the owning infrastructure guidance.
---

# Monica troubleshooting

Identify the running Monica and .NET versions, actual host/environment, failed URL or operation, and first relevant error. Read only the matching diagnostic reference before changing configuration.

## Startup, host, and toolbox

| Symptom | Read |
| --- | --- |
| Guide installation, skill drift, or source binding fails | `$monica-guide` → `references/cli.md#read-a-workspace` |
| Host composition, module graph, or startup order fails | `$monica-infra-hosting` → `references/host-composition.md` |
| Missing DI service, lifetime mismatch, or decoration issue | `$monica-infra-hosting` → `references/dependency-injection.md` |
| Building block missing from the catalog or lacking metadata | `$monica-application-building-blocks` → `references/model/building-blocks.md#discovery-is-not-coverage` and `$monica-infra-web` → `references/building-block-catalog.md` |
| Role activation, startup validation or current resource health | `$monica-infra-hosting` → `references/application-model.md#startup-validation-and-role-health` |
| JWT signing `Secret` is rejected at startup | `$monica-infra-web` → `references/access-control.md` |

## Web API and UI

| Symptom | Read |
| --- | --- |
| Expected HTTP route is missing or belongs to an inactive role | `$monica-infra-web` → `references/endpoints-and-execution.md#role-owned-endpoint-admission` |
| Route works but is absent from Swagger documents | `$monica-infra-web` → `references/api-documentation-and-visibility.md` |
| Execution behavior did not run or plan is missing | `$monica-infra-execution` → `references/execution-pipeline.md#diagnose-a-missing-behavior` |
| HTTP request returns 401/403 or CORS fails | `$monica-infra-web` → `references/access-control.md` |
| Blazor script 404, empty CSS, or visible but inactive controls | `$monica-infra-ui` → `references/troubleshooting/static-assets.md` |
| Blazor disconnects during navigation with `Operation lifetime retirement failed` | `$monica-ui-development` → `references/blazor-best-practices.md#diagnose-a-disconnect-during-navigation` |
| A Console page or alias denies entry, or a visible action is forbidden | `$monica-infra-ui` → `references/shell-and-access.md#operational-page-access-and-error-boundaries` |
| UI navigation works, but direct access or refresh returns 404 | `$monica-infra-ui` → `references/troubleshooting/routing-and-refresh.md` |
| Markdown local images, Mermaid diagrams, or shared UI widgets misbehave | `$monica-ui-components` reference for that component |
| Git, FileOps, Terminal, K8S, Utilities, or Swagger workbench fails | `$monica-infra-devops` reference for that workbench |

## Data, messaging, jobs, configuration, observability, and AI

| Symptom | Read |
| --- | --- |
| Generated call fails or reaches the wrong owner | `$monica-infra-execution` → `references/invocation.md` or `references/caller-context-and-authority.md` |
| Failure detail is missing or misleading | `$monica-infra-execution` → `references/exception-diagnostics.md` |
| Lock acquisition, lease renewal or shared state fails | `$monica-infra-coordination` → `references/lockers.md`, `references/leases.md` or `references/state-stores.md` |
| Worker registration or endpoint selection fails | `$monica-infra-coordination` → `references/service-discovery.md` |
| Save, transaction rollback, outbox/inbox, or migration behaves unexpectedly | `$monica-infra-persistence` → `references/troubleshooting.md` |
| EventBus delivery, Kafka batch, DataChannel, or SignalR fails | `$monica-infra-messaging` → `references/event-bus.md`, `references/kafka-console.md`, `references/data-channels.md` or `references/signalr.md#read-diagnostic-evidence` |
| Startup/Managed configuration is missing, a target conflicts, validation rejects a change, or runtime reload fails | `$monica-infra-configuration` → `references/bootstrap-and-stores.md`, `references/options-and-validation.md` or `references/runtime-changes.md` |
| Job never runs, stays queued, or fails GaussDB/Vastbase analytics casting | `$monica-infra-jobs` → `references/scheduler.md#troubleshooting` or `references/scheduler-operations.md#troubleshooting` |
| Startup seeder hangs or readiness stays unhealthy | `$monica-infra-jobs` → `references/startup-seeding.md#readiness-and-operator-workbench` |
| Logs, traces, metrics, or health evidence are missing | `$monica-infra-observability` → `references/logging.md`, `references/tracing.md`, `references/metrics.md` or `references/health-checks.md` |
| AI provider, file search, runtime skill, or MCP fails | `$monica-infra-ai` → `references/chat-and-providers.md`, `references/runtime-skills.md` or `references/mcp.md` |

Confirm the root cause through the selected checks and verify the original operation after fixing it. When canonical skill edits are in scope, use `$monica-docs-authoring` to update the owning case and route.
