---
name: monica-coding-standards
description: Design, implement, simplify or review Monica framework code. Use for responsibility boundaries, failure behavior, validation, performance and developer-facing contracts.
---

# Monica coding standards

Give each operation one owner and keep the common path efficient. Use [C# contracts](references/csharp-contracts.md) for APIs, XML documentation, options and registration. Use `$monica-architecture` for boundaries and `$monica-development` for lifecycle and results. Consumer repositories own their coding rules.

## Design for AI agents

Invest framework complexity in **explicit structure, runtime invariants, and correlatable evidence** — not boilerplate reduction. Agents write explicit application code cheaply, but cannot reconstruct lost runtime evidence or guess implicit topology.

Use the **95/5 principle** as a rule of thumb.

- **Common tasks (95%).** Make one safe default obvious through names, types and a working example. Justify each extra decision the simplest call requires.
- **Specialized tasks (5%).** Compose existing APIs first. If that falls short, expose the smallest stable extension point. Show its use and limits by example in the owning skill.

Before adding a framework abstraction, ask two questions:

1. Could a fresh agent replace it with ~20 lines of explicit application code? If yes, omit it from the core framework.
2. For the APIs that remain, could a fresh agent discover the default and follow the skill to solve a specialized task without modifying Monica?

## Solve a demonstrated problem

- Identify the caller, required behavior and owner. Monica provides shared mechanisms and enforces transport or protocol invariants; applications own sequencing, preparation, replay and business recovery.
- Remove duplicate state, obsolete paths, aliases and forwarding wrappers first. Prefer [built-in operations](references/csharp-contracts.md#prefer-built-in-operations). Introduce abstractions to express real operations, protect invariants or reduce coupling.
- Resolve ambiguous rules before adding checks. Reserve analyzers for consequential mistakes with reliable static evidence.
- **Drive diagnostics from observed gaps.** Add a diagnostic field, metric dimension or query surface only when a real failure or agent investigation could not reach a verdict without it. Correlate existing standard signals (`ILogger`, `IMeterFactory`, `Activity`, module-owned snapshots) by shared identity instead of inventing a central collector.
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
- Keep independent work running. Isolate a role or stop a host only when narrower measures cannot protect the guarantee.
- **Apply the delete-observability test.** Ask whether startup, execution, recovery or health evaluation would still need a field or dependency if all UI, logging, metrics and diagnostic tools were removed. Keep required runtime facts minimal on their owner — never store control-plane state in clearable diagnostic history or infer lifecycle/health from log levels. Leave pure diagnostic history and telemetry to optional observers through standard signals or on-demand snapshots so business code stays decoupled.
- Base readiness on current ability to serve — including freshness or forward progress, not merely zero exceptions. Report failed refreshes and optional maintenance separately while required capabilities remain available.
- Make blocked or stranded work observable. Distinguish automatic recovery from failures that require intervention.
- Recover automatically on reliable evidence, even when idle. Leave unsafe replay decisions to the application.
- Keep inspection non-destructive. Require explicit intent to rebuild or delete data.

## Scoped simplification workflow

1. Report review findings. For implementation or cleanup, edit only the authorized responsibility and preserve unrelated work.
2. Read callers, contracts and tests. Check data flow, errors, cancellation, ordering, side effects, concurrency and ownership. Before removing a wrapper verify tracking, transaction participation and other dependency-specific behavior.
3. Simplify the owner. Keep comments that explain non-obvious constraints. Extract or combine code when responsibilities justify it. Call out deliberate changes to supported behavior.
4. Verify observable behavior and failure boundaries with the required repository checks. Report what changed and what was verified.
