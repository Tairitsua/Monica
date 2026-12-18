---
name: monica-application
description: Apply Monica's Domain, Role and Host boundaries and the repository's project specification when designing, implementing or reviewing an application. Write custom application modules or select the relevant building block, runtime capability or architecture task.
---

# Monica application

## L1 — Everyday boundaries

Start here and load the `<project>-application-spec` designated by the repository. For an ordinary Handler, Entity, Query or Repository change, go directly to the matching template in `$monica-application-building-blocks`. The full architecture and specification references are not prerequisites. If a project spec is absent, inspect the existing owners and apply the shared defaults; do not invent project rules.

- **Domain:** `src/Domains/{X}/Domains.{X}` owns entities, invariants, value objects, domain services, repository interfaces and implementations, contexts and mappings. Keep business transitions on the owning entity. Never reach into another domain's database or implementation.
- **Role:** `src/Domains/{X}/Roles.{X}[.{Purpose}]` owns application entry points, handlers and autonomous integrations. Start with flat `Commands/` and `Queries/`. A new use case does not require another project, module or application layer.
- **Host:** `src/AppHost/{Product}.Host/Composition/` selects modules, providers, middleware and endpoints. Project references determine the available implementations; deployment assigns roles to logical AppIds. Configuration cannot activate code absent from the artifact. Do not put business rules in the executable.
- **Direction:** Host → Roles → own Domain → Infrastructure → Protocol → Foundation. Skip levels downward, never reference peer implementations or depend on a Host or test project from production libraries. `Platform.Infrastructure` holds genuinely shared technical code. Keep `Platform.Foundation` independent of Monica and other Platform projects.
- Put typed interfaces in `Platform.Protocol` with their DTOs, events and identifiers. Declare a domain and intent on each typed [contract](../monica-application-building-blocks/references/templates/application-contract.md). Put routes, authorization and transactions on role-owned [handlers and resource methods](../monica-application-building-blocks/references/templates/operation.md). Keep persistence, providers and host options out of Protocol.
- Domain and Role identify ownership. Host and AppId describe packaging and placement. Inject the contract for every typed business call, including calls within a role or transaction. Check authority and `ActiveOwner` placement before assuming local delivery. Private steps stay with the owning method, entity, domain service or repository.
- **Composition and commit:** Start from the simplest composition that satisfies the business promise. Generated calls default to `ApiTransaction.Shared`: prefer local generated APIs and one shared transaction for writes that must succeed together when local execution, a common writable UnitOfWork owner, compatible shared connection and isolation requirements are available. Reusable operations express business outcomes and preserve caller transaction ownership rather than opening hidden independent scopes. Select `.WithTransaction(ApiTransaction.Independent)`, queues, events, jobs, locks or extra states only for a demonstrated business or runtime constraint. An active physical transaction cannot cross HTTP. Inspect child results: returning a failure does not request rollback; explicitly abort when required. See `$monica-application-building-blocks` → `references/scenarios/composition-by-semantics.md`.
- Match each filename to the primary type, including `CommandHandler`, `QueryHandler` and `Resource` prefixes. Give discovered building blocks explicit `[BuildingBlockMetadata]`. Link real requirements with `[BuildingBlockRequirement]` on the applicable type or method.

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
