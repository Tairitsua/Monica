---
name: monica-troubleshooting
description: Diagnose Monica startup failures, missing routes, Blazor 404s or inactive pages, failed saves, delivery faults, configuration errors, and missing runtime signals. Use when a failure needs symptom-based routing to the owning infrastructure guidance.
---

# Monica troubleshooting

Identify the running Monica and .NET versions, actual host/environment, failed URL or operation, and first relevant error. Read only the matching diagnostic reference before changing configuration.

## Startup, host, and toolbox

| Symptom | Read |
| --- | --- |
| Guide installation, skill drift, or source binding fails | `$monica-guide` status/doctor guidance |
| Host composition, module graph, or startup order fails | `$monica-infra-hosting` → `references/host-composition.md` |
| Missing DI service, lifetime mismatch, or decoration issue | `$monica-infra-hosting` → `references/dependency-injection.md` |
| Role activation, quarantine, or startup fault isolation triggers | `$monica-infra-hosting` → `references/application-model.md#startup-fault-policy` |
| Startup fails because the JWT signing `Secret` keeps its built-in placeholder | `$monica-infra-web` → `references/access-control.md` |

## Web API and UI

| Symptom | Read |
| --- | --- |
| Expected HTTP route is missing or returns 503 on a quarantined role | `$monica-infra-web` → `references/endpoints-and-execution.md#role-owned-endpoint-admission` |
| Route works but is absent from Swagger documents | `$monica-infra-web` → `references/api-documentation-and-visibility.md` |
| Execution behavior did not run or plan is missing | `$monica-infra-web` → `references/execution-pipeline.md#diagnose-a-missing-behavior` |
| HTTP request returns 401/403 or CORS fails | `$monica-infra-web` → `references/access-control.md` |
| Blazor script 404, empty CSS, or visible but inactive controls | `$monica-infra-ui` → `references/troubleshooting/static-assets.md` |
| UI navigation works, but direct access or refresh returns 404 | `$monica-infra-ui` → `references/troubleshooting/routing-and-refresh.md` |
| Markdown local images, Mermaid diagrams, or shared UI widgets misbehave | `$monica-ui-components` reference for that component |
| Git, FileOps, Terminal, K8S, Utilities, or Swagger workbench fails | `$monica-infra-devops` reference for that workbench |

## Data, messaging, jobs, configuration, observability, and AI

| Symptom | Read |
| --- | --- |
| Save, transaction rollback, outbox/inbox, or migration behaves unexpectedly | `$monica-infra-persistence` → `references/troubleshooting.md` |
| EventBus delivery, Kafka batch, API invocation, DataChannel, or SignalR fails | `$monica-infra-messaging` reference for that transport |
| Startup/Managed configuration is missing, read-only, `RuntimeOutOfSync`, or rejected | `$monica-infra-configuration` → `references/bootstrap-and-stores.md`, `options-and-validation.md`, or `runtime-changes.md` |
| Job never runs, stays queued, or fails GaussDB/Vastbase analytics casting | `$monica-infra-jobs` → `references/scheduler.md#troubleshooting` or `references/scheduler-operations.md#troubleshooting` |
| Startup seeder hangs or readiness stays unhealthy | `$monica-infra-jobs` → `references/startup-seeding.md#readiness-and-operator-workbench` |
| Logs, traces, metrics, or health evidence are missing | `$monica-infra-observability` reference for that signal |
| AI provider, knowledge retrieval, runtime skill, or MCP fails | `$monica-infra-ai` reference for that capability |

Confirm the root cause through the selected checks and verify the original operation after fixing it. When canonical skill edits are in scope, use `$monica-docs-authoring` to update the owning case and route.
