---
name: monica-application-unit-testing
description: Select the test boundary, production owner, host fixture and persistence isolation for Monica application behavior. Use for domain, role, HTTP, UI and cross-domain tests.
---

# Test a Monica application

Read `$monica-application` L1 and the repository's project specification. Reuse the project's test factory and run the test project that owns the behavior.

| What must the test prove? | Start here |
| --- | --- |
| An entity or value object rejects invalid state | Construct it directly and assert the transition. |
| One type collaborates with explicit doubles | [Raw fixture limits](references/standards.md#fast-path) |
| A role implements a typed command or query | [Call the domain API](references/templates.md#typed-operations) through a scenario host. |
| An HTTP client can reach a route with the intended policy and payload | [Use the HTTP receiver](references/templates.md#http-operations), including for HTTP-only actions. |
| A nested call respects its parent's transaction | [Shared commit](references/templates.md#shared-local-calls) or [HTTP routing and rejection](references/templates.md#remote-typed-calls) |
| A recurring job calls an operation in the host pipeline | [Run one attempt in a scope](references/templates.md#recurring-jobs) |
| A repository participates in commit, rollback or an Outbox write | [Database isolation](references/database-isolation.md) and [persistence scenarios](references/templates.md#repository-writes) |
| Real startup, placement, activation or external adapters matter | [Factory and scope rules](references/standards.md#factory-rules) |
| Choose or reorganize a test project | [Production ownership and naming](references/project-naming.md) |
| Associate tests with requirements and building blocks | [Test traits](references/standards.md#trait-rules) |

Keep the production path under test intact. Replace only its [external boundaries](references/standards.md#replacement-rules). For business UI, prove caller identity, authorization, cancellation and scope isolation through a real host. Use browser checks for navigation and appearance. Add rendering tests only on explicit request.
