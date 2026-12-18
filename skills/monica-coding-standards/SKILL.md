---
name: monica-coding-standards
description: Design, implement, simplify or review Monica framework code. Use for responsibility boundaries, failure behavior, validation, performance and developer-facing contracts.
---

# Monica coding standards

Keep the common path easy to discover, cheap to execute and owned by one component. Apply these standards during implementation and review. Use [C# contracts](references/csharp-contracts.md) for APIs, XML documentation, options and registration. Use `$monica-architecture` for boundaries and `$monica-development` for lifecycle and results. Consumer repositories own their coding rules.

## Solve a demonstrated problem

- Identify the caller, required behavior and responsible owner. Keep shared infrastructure mechanisms in Monica. Leave sequencing, preparation and business recovery with the application. For example, a calculation needing pending writes can receive prepared data from the application.
- Remove duplicated state, obsolete paths, aliases and forwarding wrappers first. Prefer [built-in operations](references/csharp-contracts.md#prefer-built-in-operations). Introduce an abstraction when it expresses a real operation, protects an invariant or reduces coupling.
- Make the usual path clear from names, types and a working example. Resolve ambiguous rules before adding checks. Reserve analyzers for consequential mistakes with reliable static evidence. Base diagnostics on actual failures and reuse existing execution data.
- Keep changes breaking by default. Document the impact. Add compatibility, migration, switches or alternate providers only for explicit requirements.

## Protect contracts at their boundary

Validate external input, required configuration and lifecycle prerequisites where they become authoritative. Let internal code rely on established guarantees. Keep invariants with the state owner. Data-only DTOs, options and immutable snapshots do not need I/O.

| Situation | Response |
| --- | --- |
| Invalid configuration or unsupported operation | Reject at the owner with an actionable error before side effects. |
| Expected business rejection | Follow the public result or exception contract. |
| Failure or cancellation | Propagate it. Recovery needs a defined trigger, semantics, cost and stopping condition. An empty result cannot hide a failure. |
| Security, authorization, isolation, transaction integrity, concurrency or resource ownership at risk | Use the smallest effective check even for a rare failure. Keep external work and expensive I/O outside critical sections. |
| Rare caller misuse outside a promised guarantee | Document responsibilities, supported behavior and pitfalls in XML and the owning skill. Avoid repeated hot-path checks and silent repairs. |

## Scoped simplification workflow

1. Report review findings. For implementation or cleanup, edit only the authorized responsibility and preserve unrelated work.
2. Read callers, contracts and tests. Check data flow, errors, cancellation, ordering, side effects, concurrency and ownership. Before removing a wrapper verify tracking, transaction participation and other dependency-specific behavior.
3. Simplify the owner. Keep comments that explain non-obvious constraints. Extract or combine code when responsibilities justify it. Call out deliberate changes to supported behavior.
4. Verify observable behavior and failure boundaries with the required repository checks. Report what changed and what was verified.
