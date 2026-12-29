# Contributing to Monica

Thanks for helping improve Monica.

Monica is currently preparing the `1.0.0` stable release. During the release-candidate phase, breaking changes are still allowed when they improve the design.

## Development Setup

Prerequisites:

- .NET 10 SDK
- Git
- A C# IDE such as JetBrains Rider or Visual Studio

Restore, build, and run the default test gate:

```bash
dotnet restore Monica.slnx
dotnet build Monica.slnx -c Release -m
powershell -File scripts/run-tests.ps1 -NoBuild   # pwsh -File ... on Linux/macOS
```

`run-tests.ps1` enumerates test projects dynamically and runs them one at a time. Its default gate
covers every test project, UI (bUnit) projects included; use `-UiOnly` for just the UI projects.
Both CI and the release workflow use this runner. It checks UI dependency boundaries in the
restored project graphs before running tests. Test assemblies retain xUnit collection parallelism.
Collections that deliberately park worker threads opt into exclusive execution.

### Agent Skill checks

When changing canonical Agent Skills, also run these checks on the final integrated tree, including after merging Skill changes from another branch or worktree:

```bash
python3 scripts/validate_agent_skills.py
python3 scripts/sync_agent_skills.py --write
python3 scripts/sync_agent_skills.py --check
python3 -m unittest discover -s scripts/tests -p 'test_agent_skill_infrastructure.py'
python3 -m unittest discover -s scripts/tests -p 'test_application_building_block_routes.py'
python3 scripts/test_agent_skills.py
```

The repository test checks every installed skill for each profile, every subset of its capabilities, and both recommendation settings. Use a named route such as `$monica-infra-execution` → `references/results.md` for an optional target. Named routes resolve against the canonical pool; relative Markdown links must resolve within the installation. Missing files and heading anchors fail validation. Do not add dependencies to fix links.

The application route tests check direct paths to [Building Blocks](skills/monica-application-building-blocks/SKILL.md) and infrastructure owners. They also match [application test excerpts](skills/monica-application-unit-testing/references/templates.md) against runnable tests in `Test.Monica.Reference.Api`, `Test.Monica.Web` and `Test.Monica.Persistence`. The template tests in `Test.Monica.Web` compile C# examples from embedded Markdown. Rebuild after editing these examples and update `Test.Monica.Web.csproj` when moving a template.

Edit Monica-owned skills only under `skills/<name>/`. The entire `.agents/` and `.claude/` roots are ignored local agent state, including commands and settings. Their `.agents/skills/<name>` and `.claude/skills/<name>` subdirectories are generated projections and must not be edited or committed. Run `python3 scripts/sync_agent_skills.py --write` after cloning or changing skills to refresh repository-local discovery. The generator owns only catalog-managed Monica directories: unrelated external skills, files, and caches are preserved; commands and settings are not generated. Monica-owned skills use portable `SKILL.md` frontmatter containing only `name` and `description`. Skill release versions live in `.monica/agent-skill-catalog.json` and `.monica/agent-skill-index.json`, not in skill frontmatter.

`validate_agent_skills.py` requires a Git checkout, rejects tracked files anywhere under `.agents/` or `.claude/`, and verifies that the repository's `.gitignore` ignores both entire roots. Local or global Git exclusions cannot satisfy this policy. Unit and release CI run this gate before generating and checking fresh projections. When changing this validation infrastructure, also run `python3 -m unittest discover -s scripts/tests -p "test*.py"`.

Merges and mirror synchronization must preserve this policy. If a modify/delete conflict brings back agent files, move any intended knowledge changes into `skills/`, keep the agent roots out of the Git index with `git rm -r --cached --ignore-unmatch -- .agents .claude` (local files remain), retain the whole-root `.gitignore` rules, then regenerate and validate. Do not resolve the conflict by committing regenerated copies; `.gitignore` alone does not remove already tracked files.

Twelve `monica-infra-*` skills (including `monica-infra-execution` for operations and results, `monica-infra-coordination` for shared state, and `monica-infra-devops` for independent workbenches) and `monica-ui-components` (for reusable Blazor UI components) own reusable consumer guidance. Keep framework-authoring contracts in their distinct skills.

Follow [reference organization](skills/monica-docs-authoring/references/reference-organization.md): capability entrypoints carry selection knowledge and direct task routing; references own execution guidance, separating runtime contracts from concise companion workbench pages. Describe current state only, keep ordinary single-member semantics in public XML documentation, and exclude internal component lifecycles, visual prototype polish, and maintainer regression checklists from consumer skills. Update the existing contract owner and affected routes together, and check published URLs before retiring a topic. The validator checks entrypoint word budgets, links, reachability, and reference health warnings; source accuracy, task completeness, and nonduplicated ownership require representative consumer-task review.

For an implementation change, check whether the catalog-owned knowledge changed:

```bash
python3 scripts/check_knowledge_impact.py --base <git-revision>
# Or inspect selected files:
python3 scripts/check_knowledge_impact.py --paths <changed-path> [more paths]
```

The checker assigns changed source files to their most specific catalog owner, requires a matching canonical `SKILL.md` or `references/` change, and reports net word deltas for changed skill entrypoints and reference Markdown, including documentation-only changes. When a catalog split drops coverage of surviving files, restore an owner or document the intentional retirement with `--no-impact`. Do **not** append commit summaries or internal UI details to references merely to satisfy the gate: when a change only affects packaged UI presentation/prototype alignment, internal component lifecycle/disposal, internal refactors, or bug fixes that preserve documented public contracts and troubleshooting steps, pass `--no-impact "reason"` and include `Knowledge-Impact: none — <concrete reason>` on its own line in the pull request body. The Knowledge Impact workflow enforces this on pull requests. [Monica.Docs](https://monica.dpdns.org/) publishes the release skills from immutable `monica-knowledge.json` bytes and checksum, alongside stable bilingual guides; it does not maintain a second module manual.

## Pull Requests

1. Open an issue or discussion first for broad design changes.
2. Keep changes focused on one feature, fix, or refactor.
3. Update the owning task reference under `skills/monica-infra-*/references/` when public behavior or reusable usage guidance changes. Update its routing, example, or behavioral check as needed in the same change, or explain why the change has no knowledge impact. Monica.Docs keeps stable guides and renders the published skills; do not duplicate module manuals.
4. Keep public XML documentation accurate for developer-facing APIs.
5. Run the relevant build and test commands before opening the pull request.

## Public Repository Publishing

Apply the [Git push limits and human confirmation procedure](PUSH_POLICY.md) to every publishing clone.

Keep internal reports, exports, and environment information in private storage. Monica's public repository excludes Office documents and PDFs. Transfer approved file changes between repositories on the public branch's history.

Use a full Git clone and Python 3.10 or later. Enable the publication hook in each publishing clone with this command.

```bash
git config --local core.hooksPath .githooks
```

If the clone already has a pre-push hook, call the publication checker from that hook. For an automated publisher, run the same check on the published and outgoing revisions before uploading.

```bash
python3 scripts/check_publication.py --base <published-revision> --tip <outgoing-revision>
```

The check covers the outgoing commit range and the tip tree. A new ref uses the publishing remote's fetched `dev` as its baseline. GitHub Actions checks updates after upload.

## Commit Messages

Release notes are generated from commit messages between release tags. Commits that affect package behavior, public APIs, documentation, or migration guidance should use Conventional Commit prefixes:

```text
feat: add module-level metrics
fix: preserve Result<string> facade data
docs: update module registration guide
refactor: simplify JobScheduler state model
feat!: remove obsolete configuration API
```

Use `feat:` for new capabilities, `fix:` for bug fixes, `docs:` for documentation, `refactor:` for behavior-preserving restructuring, `perf:` for performance work, `build:` for build or packaging changes, `ci:` for workflow changes, `test:` for test-only changes, and `chore:` for maintenance. `feature:` is accepted as an alias, but `feat:` is preferred.

Breaking changes must use `!` after the type or a `BREAKING CHANGE:` footer. Direct commits to the release branch are allowed only when they follow the same format or are intentionally non-release maintenance.

Before committing, check whether the diff is breaking from a consumer's point of view. A change is breaking when existing host applications, module authors, package consumers, documented examples, or automation may need to change code, configuration, routes, serialized data, package references, or operational assumptions.

Breaking-change indicators include renamed or removed public APIs, option properties, guide methods, builder extensions, annotations, abstractions, models, modules, facades, configuration keys, endpoints, response shapes, package IDs, documented usage, default behavior, validation rules, exception behavior, persistence formats, service discovery identity, OpenTelemetry resource identity, or Swagger document naming.

Use both forms for clarity when a breaking change exists:

```text
feat!: introduce host-bound Monica composition

BREAKING CHANGE: replace ambient Mo registration with builder.AddMonica(monica => ...); each host now owns its module graph and runtime catalogs.
```

## Coding Standards

- Follow the [Monica coding standards](skills/monica-coding-standards/SKILL.md) for responsibility ownership, simplification, validation, and failure behavior.
- Follow their [C# contracts](skills/monica-coding-standards/references/csharp-contracts.md) for public XML documentation, options, registration methods, and language conventions.
- Facades may return `Result` or `Result<T>`; internal services should use standard .NET return types and exceptions.
- Use Monica theme tokens for Console colors. Product components own their colors and styles.

## Stable API review

The first stable release publishes `monica-stable-api.zip` alongside the packages. It contains the actual `lib` and `ref` DLLs of the [Stable packages](eng/package-tiers.json). Templates and the generator have no application library assets. Release candidates do not replace the baseline.

Unit Tests compares the package smoke test's assemblies with the latest stable release. Review the job summary and the full `stable-api-review` artifact. ApiCompat checks the released contract against the candidate, including parameter names. The reverse comparison surfaces additions and the other side of signature changes. Review new public implementations, constructors and runtime state. Mark intended breaks in the changelog and commit. The report informs review and has no type-count limit. Missing or unreadable inputs fail the check.

To reproduce with a local feed containing one version per package, put ApiCompat on your PATH and use the release archive as the baseline.

```bash
dotnet tool install Microsoft.DotNet.ApiCompat.Tool --version 10.0.401 --tool-path .tmp/api-tools
python3 eng/stable_api.py --packages artifacts/packages .tmp/current-api.zip
PATH="$PWD/.tmp/api-tools:$PATH" python3 eng/stable_api.py --baseline monica-stable-api.zip .tmp/current-api.zip
```

## Release Process

Release tags use the `v` prefix:

```bash
git tag v1.0.0-rc.12
git push origin v1.0.0-rc.12
```

Before tagging, align `Directory.Build.props` with `python eng/sync-template-version.py --version <version>` and run `python eng/sync-template-version.py --check --version <version>`. Check the two top-level READMEs, the changelog and the matching documentation checkout against that version.

The release workflow builds, tests, packs, uploads package artifacts, publishes to NuGet when configured, generates release notes from commit prefixes with `git-cliff` and creates a GitHub pre-release for `*-rc.*` tags. It validates the canonical Agent Skills and publishes the versioned catalog, verified index, manifest, skill archive, platform-specific Framework bundles, `monica-knowledge.json` and `SHA256SUMS`. The launcher, Guide engine and Guide Web have separate release processes.

The checked-in index cannot contain the commit of the tag that contains it. After the release assets are published, roll the verified index forward in a follow-up commit before advertising the tag or preparing the next release:

```bash
curl --fail --location \
  "https://github.com/Tairitsua/Monica/releases/download/<tag>/agent-skill-index.json" \
  --output .tmp/<tag>-agent-skill-index.json
python3 scripts/roll_forward_agent_skill_index.py \
  --released-index .tmp/<tag>-agent-skill-index.json \
  --expected-tag <tag> \
  --write
python3 scripts/sync_agent_skills.py --write
python3 scripts/validate_agent_skills.py
```

The roll-forward command accepts only additive history from the expected immutable release asset. A later release also downloads the previous tag's verified index and fails if the asset is unavailable, omits history, or rewrites an existing version mapping.

## Security Issues

Do not report security vulnerabilities in public issues. Follow [SECURITY.md](SECURITY.md).
