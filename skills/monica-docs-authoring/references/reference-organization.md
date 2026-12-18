# Organize knowledge by when it is needed

Use this guide when maintaining canonical skill entrypoints and references. A skill owns a capability; its files divide the information needed to select and perform work.

## Four responsibilities

| Layer | Responsibility |
| --- | --- |
| Frontmatter description | Activation: when this skill applies and which adjacent tasks belong elsewhere. |
| `SKILL.md` | Selection: which reference or capability fits the current task. |
| Task references | Execution: minimal setup, cross-member workflows, counter-intuitive traps, public Facade contracts, and reusable troubleshooting. |
| Source, XML docs, and tests | Evidence: single-member API semantics, internal invariants, and behavioral proofs. |

An entrypoint is loaded when the skill is activated. Put selection knowledge there so the agent can choose a reference without first opening another introduction. Ask: **would removing this sentence make the agent choose the wrong guidance?** If the sentence instead explains how to perform the operation, it belongs in the owning reference.

## Application knowledge ownership

Separate four questions: **who owns** the knowledge, **which artifact** carries it (the responsibilities above), **what the passage does** (Contract, Reminder or Example), and **how binding** the rule is (Mandatory, Allowed or Example; see `$monica-application` → `references/00-application-specification.md#rule-strength`). These dimensions are independent. A template can illustrate a mandatory rule without making its example names mandatory.

The four owners below divide responsibility, **not loading order**. Read Application L1 and the designated project spec first; follow only the routes needed by the task.

| Owner | Maintain here | Route elsewhere |
| --- | --- | --- |
| Application (`$monica-application`) | Universal everyday boundaries, dependency direction, architecture and specification evolution | Concrete implementation shapes and runtime mechanics |
| Building Blocks (`$monica-application-building-blocks`) | Selection by business semantics, type shape, naming, placement, metadata and connected examples | Registration, provider configuration and delivery guarantees |
| Infrastructure (`monica-infra-*`) | Public APIs, prerequisites, defaults, runtime behavior, failures and diagnostics | Application folder conventions and project adaptations |
| Project Spec (`<project>-application-spec`) | Adopted local choices, product extensions, justified deviations and verification | Universal rules, duplicated infrastructure manuals and ordinary feature history |

## Contract, Reminder and Example

| Passage | Authoring rule |
| --- | --- |
| **Contract** | Keep the complete rule, applicability, consequences and exceptions at one authoritative owner. Update it and its incoming routes together. A contract may describe a required boundary or an allowed choice. |
| **Reminder** | Prevent a consequential mistake with at most one short sentence and a direct route to the contract. For example: “A flush is not a commit; see [transactions](../../monica-infra-persistence/references/transactions.md).” Do not duplicate defaults, mechanisms, sequences or exceptions. |
| **Example** | Demonstrate a decision with the smallest coherent code or scenario. Distinguish placeholders and illustrative choices from requirements; do not imply that every use case needs all the types shown. Keep executable examples aligned with their behavioral checks. |

For example, Infrastructure owns transaction participation. A Building Blocks selector may warn that a local subscriber does not join the writer's transaction, then link to the decision. An order example can demonstrate that choice without defining a second transaction policy.

## Capability entrypoints

Use a concise `Task | Read` table in `monica-infra-*`, `monica-ui-components`, and `monica-troubleshooting` entrypoints. Express one decision per row and link directly to its owner. Group rows under short `##` headings when an entrypoint spans several task areas (for example, host composition vs diagnostics).

Keep `monica-infra-*` and `monica-ui-components` entrypoints within **500 whitespace-separated body words**, and `monica-troubleshooting` within **600 body words**, excluding frontmatter. The application router may use **800 body words** for its everyday red lines and task routes; deeper architecture belongs in selected references. Physical lines are intentionally uncapped so readable tables, blank lines, and grouping headings are never penalized. Do not repeat the `$monica-guide source resolve` fallback note in individual capability entrypoints: managed workspace instructions and routers already own source-resolution guidance.

For `monica-application-building-blocks`, aim for **450–550 body words** with a **hard limit of 600**, excluding frontmatter. This is not a family-wide application budget. Link directly from Application to the selector, from the selector to each template or scenario, and from there to the authoritative infrastructure task. In a table, keep an optional skill and its named path in the same cell: `$monica-infra-jobs` → `references/scheduler.md`.

## Ownership and exclusion map

Before adding prose to a consumer skill reference, ask: **does this change a consumer's architectural choice, line of code, or troubleshooting action?** If not, route the fact to its actual owner instead of appending it to a skill reference:

| Content kind | Authoritative home (not consumer infra skills) |
| --- | --- |
| Ordinary single-type or single-member semantics (property, flag, or DTO field meanings) | Public XML documentation on the declaring C# symbol. Keep only counter-intuitive defaults or high-consequence traps as a short sentence in the reference. |
| `internal` types, private page/component state machines, async disposal/lock internals | Code comments and unit/component tests. |
| Packaged UI visual polish, pixel dimensions, prototype-alignment details, or routine widget interactions | Prototype/design docs or `$monica-ui-development`; never consumer infra references. |
| Maintainer regression verification checklists (`When changing these boundaries, verify...`) | Owning test projects or `$monica-unit-testing`. |
| Module-author extension points (for example, `Describe(...)` contributions or module authoring patterns) | `$monica-development` or `$monica-ui-development`. |
| Pre-1.0 breaking migration notes (`Migration: ...`, `consumers must replace...`) | Conventional Commit `BREAKING CHANGE:` footers and release notes; skills describe the current state only. |

## References follow their purpose

- **Inverted pyramid (never top-post):** open every reference with the primary setup, call sequence, or decision table. Place niche provider caveats, Manual-mode constraints, and edge-case failure paths in later named `##` sections. Never prepend a PR fix note above basic usage.
- **Scannable headings and concise paragraphs:** any reference over **600 words** must organize tasks under `##` headings so agents can jump directly by outline or `#anchor`. Prefer short paragraphs (under ~180 words), bullet lists, and comparison tables over prose walls. Split a reference when independently selectable tasks exceed ~2,500 words or serve different readers.
- **Runtime vs companion workbench split:** keep runtime API and registration contracts separate from companion operator UI guidance. Companion UI references (such as `*-workbench.md` or `*-diagnostics.md`) stay concise (~300–600 words): host registration, authorization options, routes, and easily misread diagnostic semantics. Independent DevOps tools belong in `$monica-infra-devops`, and reusable Blazor UI components belong in `$monica-ui-components`.
- **No mandatory overview hop:** `overview.md` has no privileged role. Keep prerequisites explicit through direct links to existing owners.

## Troubleshooting ownership

`monica-troubleshooting` routes symptoms to the failing boundary, linking directly to the owning skill and specific reference or section whenever a symptom has clear branches. Concrete diagnostic knowledge stays in the owning `monica-infra-*` or `monica-ui-components` reference so implementation changes keep diagnostics aligned. Use named skill routes with exact reference paths for optional skills absent from some profiles; adding a diagnostic route must not silently pull optional capabilities into a profile.

A reusable case states its symptoms and runtime conditions, checks that distinguish likely causes, the supported correction, and how to verify recovery. Consolidate matching causes, replace outdated steps, and keep machine paths, dates, and unverified theories out of canonical guidance.

## Maintain existing owners

Use catalog `publication` ownership to locate the capability, then inspect current public APIs, XML docs, examples, and behavioral tests. Search the whole `skills/` tree, including test templates and `agents/openai.yaml`, for current and former names, diagnostic IDs and consumer terms. Trace examples through an executable caller or test. For copyable code, compile the published Markdown blocks in a test or check that each excerpt matches a runnable example. Check registration, authorization, execution and the observable result. Reconcile affected public XML comments, examples and routes alongside the owning reference.

When a change only adjusts packaged UI presentation, internal component lifecycle, or internal implementation without changing documented consumer contracts or troubleshooting steps, pass `--no-impact "<reason>"` to `check_knowledge_impact.py` rather than appending a commit summary to a reference. Review the net word delta printed by `check_knowledge_impact.py` and the reference health warnings from `validate_agent_skills.py` to keep references focused.

When a topic moves, update incoming Markdown links and `#anchor` fragments across skills. Every reference must remain reachable from its own entrypoint through local links. Use `$monica-infra-execution` → `references/results.md#reading-and-forwarding` as the named-route format. Named paths resolve against the canonical pool even for optional profiles. Missing files and heading anchors fail validation; size and paragraph findings remain advisory. Run the validation, projection, and profile-link checks in `CONTRIBUTING.md`. Walk representative consumer tasks from selection to outcome: identify the effective access policy, follow an example through its public API, or open the referenced component contract. See [documentation ownership](docs-information-architecture.md) for publication.
