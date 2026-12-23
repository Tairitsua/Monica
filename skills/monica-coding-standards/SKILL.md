---
name: monica-coding-standards
description: Design, implement, simplify or review Monica framework code. Use for responsibility boundaries, failure behavior, validation, performance and developer-facing contracts.
---

# Monica coding standards

Give each operation one owner and keep the common path efficient. Use [C# contracts](references/csharp-contracts.md) for APIs, XML documentation, options and registration. Use `$monica-architecture` for boundaries and `$monica-development` for lifecycle and results. Consumer repositories own their coding rules.

## Design for AI agents

Use the **95/5 principle** as a rule of thumb.

- **Common tasks (95%).** Make one safe default obvious through names, types and a working example. Justify each extra decision the simplest call requires.
- **Specialized tasks (5%).** Compose existing APIs first. If that falls short, expose the smallest stable extension point. Show its use and limits by example in the owning skill.

For major API changes, could a fresh agent discover the default and follow the skill to solve a specialized task without modifying Monica?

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
| Failure or cancellation | Propagate it to the caller or supervisor. An empty result cannot hide a failure. Bound retry costs and define when to stop. |
| Security, authorization, isolation, transaction integrity, concurrency, resource lifetime, ownership or protocol correctness at risk | Use the smallest effective check even for a rare failure. Keep external work and expensive I/O outside critical sections. |
| Rare caller misuse outside a promised guarantee | Document responsibilities, supported behavior and pitfalls in XML and the owning skill. Avoid repeated hot-path checks and silent repairs. |

## Limit the impact of failures

Before blocking work, identify the guarantee at risk, the smallest affected scope and what proves recovery.

- Accept compatible code, configuration and topology changes without additional runtime approval. Check only the contract each operation needs.
- Keep independent work running. Keep optional diagnostics, management metadata and maintenance independent of business startup and execution. Isolate a role or stop a host only when narrower measures cannot protect the guarantee.
- Base readiness on current ability to serve. Report failed refreshes and optional maintenance separately while required capabilities remain available.
- Make blocked or stranded work observable. Distinguish automatic recovery from failures that require intervention.
- Recover automatically on reliable evidence, even when idle. Leave unsafe replay decisions to the application.
- Keep inspection non-destructive. Require explicit intent to rebuild or delete data.

## Scoped simplification workflow

1. Report review findings. For implementation or cleanup, edit only the authorized responsibility and preserve unrelated work.
2. Read callers, contracts and tests. Check data flow, errors, cancellation, ordering, side effects, concurrency and ownership. Before removing a wrapper verify tracking, transaction participation and other dependency-specific behavior.
3. Simplify the owner. Keep comments that explain non-obvious constraints. Extract or combine code when responsibilities justify it. Call out deliberate changes to supported behavior.
4. Verify observable behavior and failure boundaries with the required repository checks. Report what changed and what was verified.
