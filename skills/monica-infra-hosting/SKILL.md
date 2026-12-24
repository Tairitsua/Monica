---
name: monica-infra-hosting
description: Compose a Monica host and use module diagnostics, service registration and container inspection, hosted services, application roles, domain catalogs, debug mode and system information. Use monica-application for custom application modules and monica-development for framework modules.
---

# Monica infrastructure hosting

Start with composition for module-graph or host-lifecycle problems, then select the runtime capability involved.

| Task | Read |
| --- | --- |
| Compose a Web or generic host, place native middleware, select discovery assemblies, or inspect module diagnostics | [Host composition](references/host-composition.md) |
| Write a module inside the application | `$monica-application` → `references/custom-modules.md` |
| Compose domain/role ownership, placement, startup fault isolation, or autonomous activation | [Unified application model](references/application-model.md) |
| Configure shared domain identities and display metadata for framework consumers | [Domain catalog](references/domain-catalog.md) |
| Register services, inspect the container, or decorate an interface | [Service registration and inspection](references/dependency-injection.md) |
| Register workers or diagnose their startup, state, and shutdown | [Hosted services](references/hosted-services.md) |
| Register named or typed Polly resilience pipelines and telemetry enrichment | [Resilience pipelines](references/resilience.md) |
| Inspect host identity, startup timing or opt-in self-restart | [System information](references/system-information.md) |
| Inspect module discovery, activation and startup timing | [Module System workbench](references/host-composition.md#module-system-workbench) |
| Configure unified debug disclosure, distinguish access/reveal policies, or inspect restart state | [Debug mode](references/debug-mode.md) |

For distributed locks, leases, discovery and shared state use `$monica-infra-coordination`; for observable instances use `$monica-infra-observability` → `references/observable-instances.md`; for exception disclosure use `$monica-infra-execution` → `references/exception-diagnostics.md`.
