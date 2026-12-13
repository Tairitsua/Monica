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

## Capability entrypoints

Use a concise `Task | Read` table in `monica-infra-*`, `monica-ui-components`, and `monica-troubleshooting` entrypoints. Express one decision per row and link directly to its owner. Group rows under short `##` headings when an entrypoint spans several task areas (for example, host composition vs diagnostics).

Keep `monica-infra-*` and `monica-ui-components` entrypoints within **500 whitespace-separated body words**, and `monica-troubleshooting` within **600 body words**, excluding frontmatter. The application router may use **800 body words** for its everyday red lines and task routes; deeper architecture belongs in selected references. Physical lines are intentionally uncapped so readable tables, blank lines, and grouping headings are never penalized. Do not repeat the `$monica-guide source resolve` fallback note in individual capability entrypoints: managed workspace instructions and routers already own source-resolution guidance.

A cross-reference reminder is an exception for a consequential distinction: at most one short sentence with a link to its owner, such as "A flush is not a commit; see [transactions](../../monica-infra-persistence/references/transactions.md)." Do not append its mechanism, default values, sequence, or exceptions. Each contract has one authoritative explanation; the reminder must not become another place to maintain that explanation.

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

Use catalog `publication` ownership to locate the capability, then inspect current public APIs, XML docs, examples, and behavioral tests. For each public contract update, search the entire canonical `skills/` tree using current and former API names, diagnostic IDs, and consumer terminology. Reconcile matching instructions, public XML comments, and examples in the same change.

When a change only adjusts packaged UI presentation, internal component lifecycle, or internal implementation without changing documented consumer contracts or troubleshooting steps, pass `--no-impact "<reason>"` to `check_knowledge_impact.py` rather than appending a commit summary to a reference. Review the net word delta printed by `check_knowledge_impact.py` and the reference health warnings from `validate_agent_skills.py` to keep references focused.

When a topic moves, update incoming Markdown links and `#anchor` fragments across skills. Every reference must remain reachable from its own entrypoint through local links. Use `$monica-infra-execution` → `references/results.md#reading-and-forwarding` as the named-route format. Named paths resolve against the canonical pool even for optional profiles. Missing files and heading anchors fail validation; size and paragraph findings remain advisory. Run the validation, projection, and profile-link checks in `CONTRIBUTING.md`. Walk representative consumer tasks from selection to outcome: identify the effective access policy, follow an example through its public API, or open the referenced component contract. See [documentation ownership](docs-information-architecture.md) for publication.
