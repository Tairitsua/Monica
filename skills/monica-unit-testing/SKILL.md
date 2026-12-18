---
name: monica-unit-testing
description: Design, implement and review Monica framework tests and shared test infrastructure. Select the right boundary for module composition, raw collaboration, persistence, UI behavior or source generation.
---

# Test Monica framework behavior

Read `tests/README.md` for suite ownership and execution. Use `$monica-application-unit-testing` for business applications. Choose the smallest boundary that exercises the behavior you claim.

| Behavior | Test boundary |
| --- | --- |
| Invariant, parser, validator or pure calculation | Construct directly with deterministic inputs. |
| One type with explicit collaborators | [Raw Building Block fixture](references/standards.md#raw-building-blocks) |
| Module graph, DI, options, activation, hosted lifecycle or cross-scope effects | [Scenario host](references/standards.md#scenario-ownership) |
| EF mapping, transactions, projections or delivery | [Persistence scenarios](references/standards.md#persistence-scenarios) |
| Generated contracts, diagnostics or operation bindings | [Roslyn isolation](references/standards.md#source-generator-isolation) |
| User-requested Blazor behavior tests | [UI verification](references/standards.md#ui-verification) |
| Placement, shared helpers and examples | [Layout](references/standards.md#layout) and [existing suites](references/samples.md) |
| Timing, cancellation, results or simultaneous hosts | [Isolation](references/standards.md#isolation-and-parallelism) and [assertions](references/standards.md#core-assertions) |

Run the owning project during iteration. The repository gate includes existing UI tests. Keep builds and test processes that share outputs sequential.
