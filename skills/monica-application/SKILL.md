---
name: monica-application
description: Apply the shared Monica application specification and the repository's project specification before designing, implementing, refactoring, or reviewing a Monica application, its boundaries, or BuildingBlocks.
---

# Monica Application

Use this skill before application design, implementation, refactoring, or review, including when entering through a granular application skill. Read the [shared specification](references/00-application-specification.md) and [unified domain/role architecture](references/03-unified-architecture.md), then the repository-designated `<project>-application-spec` skill and the references relevant to the affected boundary. Apply its adopted project-specific development rules alongside the shared defaults.

Compose existing Building Blocks and documented infrastructure capabilities first. A new business flow or a combination without an exact example is ordinary implementation when each building block preserves its approved responsibility and contracts. Read [specification evolution](references/01-specification-evolution.md) when that composition exposes a concrete rule conflict or an uncovered architectural contract. Use the [project specification contract and template](references/02-project-specification-skill.md) when adopting or maintaining a repository specification. A missing project specification does not authorize inventing its architecture; use the shared defaults and inspect the source. Create the minimal entrypoint when adopting the project skill.

## Routing

- Container images, Kubernetes placement, Helm packaging, CI promotion or site upgrades: use `$monica-application-deployment`.

- Runtime failures, missing routes, inactive UI, or unsuccessful infrastructure operations: use `$monica-troubleshooting` to select the failed boundary and its diagnostic guidance.

- Business presentation layout, references, product navigation, or local/remote calls: use `$monica-application-ui`; implement its pages and state with `$monica-application-ui-development`.

- Exact Monica source or an unavailable named skill/reference: use `$monica-guide source resolve --repository monica --json` as a read-only locator, then read canonical `skills/<name>/SKILL.md` and the specified reference.
- Role placement, host composition, and combined or split deployment: read [deployment and active resources](references/03-unified-architecture.md#deployment-and-active-resources).
- Startup versus managed settings, environment-file selection, or the local Manual profile: read [startup and local execution](references/04-startup-and-local-execution.md).
- Migration project placement, schema/history ownership, database consolidation or deployment preflight: read [database layout and migrations](references/05-database-migrations.md), then the project's migration and deployment guidance.
- Feature implementation or review of handlers, entities, repositories, events, jobs, seeders, host services, CRUD adapters, controllers, Facades, and other support types: use `$monica-application-building-block-development`.
- Sociable application tests, `MonicaTestApplicationFactory`, handler or repository scenarios, and database isolation: use `$monica-application-unit-testing`.
- Consumer setup and use of Monica infrastructure: route to `$monica-infra-persistence`, `$monica-infra-messaging`, `$monica-infra-jobs`, `$monica-infra-configuration`, `$monica-infra-hosting`, `$monica-infra-observability`, `$monica-infra-ai`, `$monica-infra-web`, `$monica-infra-ui`, `$monica-ui-components`, or `$monica-infra-devops` for the capability in use.

## Apply the Specification

Use the unified domain/role layout and check actual deployment placement in host composition and configuration. Update the project skill when a project-specific development rule changes. Ordinary features use the existing rules.
