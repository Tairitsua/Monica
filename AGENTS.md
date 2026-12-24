# Monica

Monica is modular .NET infrastructure for agent-driven development. `Monica.slnx` is the solution; do not introduce `Monica.sln`.

## Working rules

- Before any push, enable and run the [Git push policy](PUSH_POLICY.md). Media, binary or temporary files, files over 1 MiB, and pushes over 10 MiB need the human's explicit confirmation of that exact push; once confirmed, the agent sets the approval variable itself, pushes, and removes the variable. Agents may not push without that confirmation, grant exceptions, or bypass the pre-push check.
- Code comments and XML documentation in this repository are also English; sibling and consumer repositories own their own conventions.
- Keep Monica lean, fast, and easy for agents to reason about. Invest abstractions in explicit structure, runtime invariants, and correlatable evidence rather than boilerplate reduction, and follow the [95/5 principle](skills/monica-coding-standards/SKILL.md#design-for-ai-agents). Give common tasks one clear default and use skills to teach agents how to compose or extend Monica for specialized needs.
- Keep responsibilities clear and runtime overhead low. Avoid runtime guards for rare edge cases or caller misuse outside the contract. Document these limits in XML docs and skills. Always protect security, isolation and consistency.
- Breaking changes are the default unless compatibility or migration is explicitly requested: do not add migration code, legacy fallbacks, or backward-compatibility shims unprompted—keep the framework clean and note breaking changes clearly.
- Apply the [Monica coding standards](skills/monica-coding-standards/SKILL.md) when designing, implementing, reviewing, or simplifying framework code; keep refactoring within the requested scope.
- Document public and developer-facing contracts, including meaningful option defaults, registration prerequisites, and lifecycle/ownership constraints. Use the [C# contracts](skills/monica-coding-standards/references/csharp-contracts.md) when changing C# APIs.
- Read [CONTRIBUTING.md](CONTRIBUTING.md) before committing or preparing a release; follow its Conventional Commit policy.
- Follow the [public repository publishing checks](CONTRIBUTING.md#public-repository-publishing) before uploading branches or tags.

## Task routing

Load the skills relevant to the current work; details belong there rather than in this file.

| Work | Skill |
| --- | --- |
| Framework implementation and module boundaries | `monica-framework`, then `monica-development` or `monica-architecture` |
| Consuming infrastructure in an application | `monica-application`, the project specification and the matching `monica-application-building-blocks` template; `monica-infra-execution` for calls and results, `monica-infra-coordination` for shared state, or the relevant `monica-infra-*` skill |
| Business presentation and feature development | `monica-application-ui` |
| Blazor components, themes, or user-facing strings | `monica-ui-development`; also `monica-ui-localization` when text or resources change |
| Framework tests and shared test infrastructure | `monica-unit-testing` |
| Canonical skills, public guidance, or documentation ownership | `monica-docs-authoring` |
| Guide engine, setup, or release contracts | `monica-guide`; engine changes use its framework-development reference |
| Coding standards, code review, and focused simplification | `monica-coding-standards`; module-boundary redesign uses `monica-architecture` |

For exact dependency behavior, use `inspect-dependency-source` when available and resolve the version actually in use. For uncertain Microsoft APIs, use `microsoft-docs` or `microsoft-code-reference` with official sources. Read dependency versions from project/package metadata instead of copying them into these instructions.

## Verification

For code changes, use the standard gate:

```text
dotnet build Monica.slnx -m -c Release
powershell -File scripts/run-tests.ps1 -NoBuild
```

- Use `pwsh` in place of `powershell` where appropriate. Do not run `dotnet test Monica.slnx`; use the runner or the affected test project.
- Monica builds must have zero warnings. This requirement applies only to this Monica repository; sibling and consumer repositories own their verification rules. Resolve warnings rather than suppressing them with `NoWarn` or other suppressions unless explicitly required by the user.
- Avoid concurrent build/test processes that share dependencies or output paths. Use MSBuild parallelism inside one build with `-m`.
- The standard gate includes the existing UI (bUnit) tests. Add UI rendering tests only on explicit user request, and use browser smoke checks for UI changes. Requested UI tests protect behavior contracts, not layout, CSS classes, localized-key presence, or visual composition; details are in `monica-unit-testing`.
- For skill or documentation changes, run their validators described in `CONTRIBUTING.md`; do not run unrelated builds or tests.

## Knowledge ownership

- Edit Monica skills only in `skills/<name>/`. `.agents/` and `.claude/` are ignored local agent state; their `skills/` subdirectories are generated projections. Regenerate with `python scripts/sync_agent_skills.py --write` after cloning or changing skills, and never commit either root, including during merges or synchronization.
- Before completing a skill change, run the [Agent Skill checks](CONTRIBUTING.md#agent-skill-checks), including the installed-profile link test. Run them again on the integrated tree after merging Skill changes.
- When implementation changes public behavior or yields verified reusable guidance, update the owning task reference, its routing when needed, and the relevant example or behavioral check in the same change. Follow `monica-docs-authoring` for topic boundaries; replace obsolete guidance rather than appending session notes.
- Run `python scripts/check_knowledge_impact.py --base <base-ref>` for infrastructure changes. If guidance is unaffected, pass `--no-impact "<concrete reason>"` and record that rationale in the PR's Knowledge impact section.
- The catalog at `.monica/agent-skill-catalog.json` owns skill routing, source ownership, and release projections. Monica.Docs owns stable editorial guides and renders published skills; do not create parallel module manuals here.

## Maintaining instructions

Keep this file limited to stable repository-wide rules and task routing. Put implementation procedures in the owning skill, contributor/release workflows in `CONTRIBUTING.md`, and machine-specific setup in personal skills or user-level instructions. Dates, incident narratives, test counts, timings, and migration status belong in change history or memory. Update the existing owner instead of duplicating a rule. `CLAUDE.md` imports this file.

## Standalone Guide ownership

The launcher and Guide engine live in the sibling private `../Monica.Guide` repository. Monica.Docs owns Guide Web and the download pages. This repository publishes Framework code and skills-only bundles with `scripts/build_framework_bundle.py`; it does not build or distribute a Guide executable. Keep changes to the launcher, engine and frontend in their owning repositories.
