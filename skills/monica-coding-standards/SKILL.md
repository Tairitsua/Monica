---
name: monica-coding-standards
description: Design, implement, simplify or review Monica framework code. Use for responsibility boundaries, failure behavior, validation, performance and developer-facing contracts.
---

# Monica coding standards

Give each operation one owner and keep the common path efficient. Use [C# contracts](references/csharp-contracts.md) for APIs, XML documentation, options and registration. Use `$monica-architecture` for boundaries and `$monica-development` for lifecycle and results. Consumer repositories own their coding rules.

## Design for AI agents

Use the **95/5 principle** as a rule of thumb for what belongs in the framework.

- **Common tasks (95%).** Make one safe default obvious through names, types and a working example. Justify each extra decision the simplest call requires.
- **Specialized tasks (5%).** Show how to compose existing APIs in the owning skill. Leave business decisions to the application. If a specific edit can expose a limitation, tell the agent when to warn the developer and what to check.

**What would break without this option, fallback or runtime check?** Leave it out if a fresh agent can follow the skill to solve the task and Monica still [honors its guarantees](#protect-contracts-at-their-boundary). If existing APIs cannot meet a demonstrated need shared by applications, expose the smallest stable extension point and show its limits by example.

## Solve a demonstrated problem

- Identify the caller, required behavior and owner. Monica provides shared mechanisms. Applications own sequencing, preparation and business recovery. An application can prepare data from pending writes for a calculation.
- A framed TCP sender must prevent partial writes from corrupting subsequent frames. The application decides whether replay is safe.
- Remove duplicate state, obsolete paths, aliases and forwarding wrappers first. Prefer [built-in operations](references/csharp-contracts.md#prefer-built-in-operations). Introduce abstractions to express real operations, protect invariants or reduce coupling.
- Resolve ambiguous rules before adding checks. Reserve analyzers for consequential mistakes with reliable static evidence. Base diagnostics on actual failures and reuse existing execution data.
- Keep changes breaking by default. Document the impact. Add compatibility, migration, switches or alternate providers only for explicit requirements.

## Protect contracts at their boundary

Validate external input, required configuration and lifecycle prerequisites where they become authoritative. Let internal code rely on established guarantees. Keep invariants with the state owner. Data-only DTOs, options and immutable snapshots do not need I/O.

| Situation | Response |
| --- | --- |
| Invalid configuration or unsupported operation | Reject at the owner with an actionable error before side effects. |
| Expected business rejection | Follow the public result or exception contract. |
| Failure or cancellation | Propagate it. Recovery needs a defined trigger, semantics, cost and stopping condition. An empty result cannot hide a failure. |
| Security, authorization, isolation, transaction integrity, concurrency, resource lifetime, ownership or protocol correctness at risk | Use the smallest effective check even for a rare failure. Keep external work and expensive I/O outside critical sections. |
| Rare caller misuse outside a promised guarantee | Document responsibilities, supported behavior and pitfalls in XML and the owning skill. Avoid repeated hot-path checks and silent repairs. |

## Scoped simplification workflow

1. Report review findings. For implementation or cleanup, edit only the authorized responsibility and preserve unrelated work.
2. Read callers, contracts and tests. Check data flow, errors, cancellation, ordering, side effects, concurrency and ownership. Before removing a wrapper verify tracking, transaction participation and other dependency-specific behavior.
3. Simplify the owner. Keep comments that explain non-obvious constraints. Extract or combine code when responsibilities justify it. Call out deliberate changes to supported behavior.
4. Verify observable behavior and failure boundaries with the required repository checks. Report what changed and what was verified.
