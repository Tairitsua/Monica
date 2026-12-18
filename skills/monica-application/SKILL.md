---
name: monica-application
description: Apply Monica's Domain, Role and Host boundaries and the repository's project specification when designing, implementing or reviewing an application. Write custom application modules or select the relevant building block, runtime capability or architecture task.
---

# Monica application

## L1 — Everyday boundaries

Load the repository's `<project>-application-spec` with this entry. If absent, inspect existing owners and use shared defaults. Go straight to the matching [building block](../monica-application-building-blocks/SKILL.md) for ordinary changes.

| Question | Decision |
| --- | --- |
| **Domain** — Who can change the state? | `src/Domains/{X}/Domains.{X}` owns invariants, entities, domain services, repositories and mappings. Never access another domain's tables or implementation. |
| **Role** — Who implements the behavior? | `src/Domains/{X}/Roles.{X}[.{Purpose}]` owns handlers, resource methods and autonomous integrations. Start with flat `Commands/` and `Queries/`. |
| **Host** — What code ships? | `src/AppHost/{Product}.Host/Composition/` selects implementations, modules, providers, middleware and endpoints. Configuration cannot add missing code. |
| **AppId** — Which roles are active here? | Placement selects role-owned receivers and autonomous work. Replicas share an AppId. |
| **Operation** — What can callers invoke? | Put [typed APIs](../monica-application-building-blocks/references/templates/application-contract.md), DTOs, events and IDs in `Platform.Protocol`. [Implementations](../monica-application-building-blocks/references/templates/operation.md) own public routes, authorization and transaction policy. |
| **Invocation** — Where does a call run? | Inject the domain API even within one role. Ordinary calls prefer a packaged implementation, including a passive one. Check authority and `ActiveOwner` before assuming local execution. |
| **UnitOfWork** — What commits together? | Prefer one writable transaction for joint success. Local generated calls default to `Shared` participation. Verify a common connection and compatible isolation. A failed result alone permits commit. |

Keep dependencies flowing **Host → Roles → own Domain → Infrastructure → Protocol → Foundation**. Skip levels downward as needed. Keep peers independent, shared technical code in `Platform.Infrastructure` and `Platform.Foundation` free of Monica and other Platform dependencies. Production libraries never depend on hosts or tests.

Start with the smallest local design. A different domain, role or AppId alone requires neither HTTP nor a separate commit. Keep private steps on the owning method, entity, domain service or repository. Check [composition decisions](../monica-application-building-blocks/references/scenarios/composition-by-semantics.md) before introducing independent writes, asynchronous handoffs or coordination.

Match filenames to primary types. Give discovered building blocks explicit `[BuildingBlockMetadata]` and link real requirements with `[BuildingBlockRequirement]` on the relevant type or method.

## L2 — Select the task

| Task | Read |
| --- | --- |
| Choose commit, async, concurrency or state boundaries | `$monica-application-building-blocks` → `references/scenarios/composition-by-semantics.md` |
| Implement a building block, choose its folder or record metadata | `$monica-application-building-blocks` → `SKILL.md` |
| Verify a behavior or choose a test fixture | `$monica-application-unit-testing` |
| Design or implement business pages, forms and state | `$monica-application-ui` |
| Compose a host or configure settings | `$monica-infra-hosting` or `$monica-infra-configuration` |
| Write a custom Monica module inside an application | [Application-owned modules](references/custom-modules.md) |
| Invoke operations, handle results or control persistence | `$monica-infra-execution` or `$monica-infra-persistence` |
| Publish HTTP endpoints or host UI | `$monica-infra-web`, `$monica-infra-ui` or `$monica-ui-components` |
| Coordinate instances, deliver messages or schedule work | `$monica-infra-coordination`, `$monica-infra-messaging` or `$monica-infra-jobs` |
| Add telemetry, AI or independent workbenches | `$monica-infra-observability`, `$monica-infra-ai` or `$monica-infra-devops` |
| Diagnose a failure or locate missing guidance | `$monica-troubleshooting` or `$monica-guide` |

## L3 — Change a boundary

| Decision | Read |
| --- | --- |
| Add a domain or role, split contracts or hosts, or generate an ApplicationCatalog | [Unified architecture](references/03-unified-architecture.md) |
| Change topology, isolation or deployment artifacts | [Placement](references/03-unified-architecture.md#deployment-and-active-resources), [startup fault policy](../monica-infra-hosting/references/application-model.md#startup-fault-policy) or `$monica-application-deployment` |
| Change startup inputs or use the Manual profile | [Startup and local execution](references/04-startup-and-local-execution.md) |
| Change schema ownership or migrate data | [Database migrations](references/05-database-migrations.md) |
| Interpret rule strength or maintain a project spec | [Specification](references/00-application-specification.md) or [project template](references/02-project-specification-skill.md) |

Compose existing capabilities first. Use [specification evolution](references/01-specification-evolution.md) only for a concrete gap or conflict, not merely a missing example. Record adopted reusable project conventions, not ordinary features.
