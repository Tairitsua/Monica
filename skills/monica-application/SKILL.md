---
name: monica-application
description: Apply Monica's Domain, Role and Host boundaries and the repository's project specification when designing, implementing or reviewing an application. Write custom application modules or select the relevant building block, runtime capability or architecture task.
---

# Monica application

## Choose the smallest starting point

- Adding one capability to an existing host? Go directly to its infrastructure skill. For a recurring job use `$monica-infra-jobs` → `references/scheduler.md#add-one-job-to-an-existing-web-host`. Keep the host's routes and composition.
- Starting an HTTP API? Use [the three-project example](references/03-unified-architecture.md#start-with-one-http-role) and stop there until you need a shared contract or a second role.
- Extending a product? Follow its project specification and select the relevant building block below.

## L1 — Everyday boundaries

Start with the repository's `<project>-application-spec` and existing owners. Pick [one template](../monica-application-building-blocks/SKILL.md) for a command, query or resource. Add a domain API for callers in application code. Add a public route when HTTP clients need it.

| Question | Decision |
| --- | --- |
| **Domain** — Who can change the state? | `src/Domains/{X}/Domains.{X}` owns invariants, entities, domain services, repositories and mappings. Never access another domain's tables or implementation. |
| **Role** — Who implements the behavior? | `src/Domains/{X}/Roles.{X}[.{Purpose}]` owns handlers, resource methods and autonomous integrations. Start with flat `Commands/` and `Queries/`. |
| **Host** — What code ships? | `src/AppHost/{Product}.Host/Composition/` selects implementations, modules, providers, middleware and endpoints. Configuration cannot add missing code. |
| **AppId** — Which roles are active here? | Placement selects role-owned receivers and autonomous work. Replicas share an AppId. |
| **Operation** — What can callers invoke? | The role owns HTTP-only DTOs. `Platform.Protocol` owns [typed APIs](../monica-application-building-blocks/references/templates/application-contract.md), shared DTOs, events and IDs. [Commands](../monica-application-building-blocks/references/templates/operation.md#approve-an-order) and [queries](../monica-application-building-blocks/references/templates/operation.md#read-an-order-summary) own routes and policy. |
| **Invocation** — Where does a call run? | Inject the domain API even within one role. The default `LocalWhenAvailable` prefers an eligible packaged implementation even when its role is passive. Check [placement and authority](../monica-infra-execution/references/invocation.md#application-hosts-placement-and-authority) before assuming HTTP. |
| **UnitOfWork** — What commits together? | For [atomic writes](../monica-application-building-blocks/references/scenarios/composition-by-semantics.md#what-must-commit-together), start with one transaction owner and local `ApiTransaction.Shared` calls. Verify that participants share the same `DbConnection` and use compatible isolation levels. Returning a [failed result](../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort) alone still allows commit. |

Keep dependencies flowing **Host → Roles → own Domain → Infrastructure → Protocol → Foundation**. Skip levels downward as needed. Keep peers independent, shared technical code in `Platform.Infrastructure` and `Platform.Foundation` free of Monica and other Platform dependencies. Production libraries never depend on hosts or tests.

Keep private steps with their owner. A domain, role or AppId boundary alone requires neither HTTP nor a separate commit.

Match filenames to primary types. Give discovered building blocks explicit `[BuildingBlockMetadata]` and link real requirements with `[BuildingBlockRequirement]` on the relevant type or method.

## L2 — Select the task

| Task | Read |
| --- | --- |
| Choose commit, async, concurrency or state boundaries | `$monica-application-building-blocks` → `references/scenarios/composition-by-semantics.md` |
| Report progress or cancel long-running work | `$monica-infra-coordination` → `references/task-progress.md` |
| Test a typed call or database write | `$monica-application-unit-testing` → `references/templates.md#typed-operations` or `references/templates.md#repository-writes` |
| Build pages, forms or state | `$monica-application-ui` |
| Protect a page and its actions | `$monica-application-ui` → `references/feature-development.md#protect-a-product-page-and-command` |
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
| Add a domain or role, split contracts or hosts, or generate an ApplicationCatalog | [Project layout](references/03-unified-architecture.md#physical-ownership) and [ownership declarations](references/03-unified-architecture.md#ownership-artifact-composition-and-compiled-metadata) |
| Change topology, startup inputs or deployment artifacts | [Placement](references/03-unified-architecture.md#deployment-and-active-resources), [startup validation](../monica-infra-hosting/references/application-model.md#startup-validation-and-role-health) or `$monica-application-deployment` |
| Change startup inputs or use the Manual profile | [Startup and local execution](references/04-startup-and-local-execution.md) |
| Change schema ownership or migrate data | [Database migrations](references/05-database-migrations.md) |
| Interpret rule strength or maintain a project spec | [Specification](references/00-application-specification.md) or [project template](references/02-project-specification-skill.md) |

Compose existing capabilities first. Use [specification evolution](references/01-specification-evolution.md) only for a concrete gap or conflict, not merely a missing example. Record adopted reusable project conventions, not ordinary features.
