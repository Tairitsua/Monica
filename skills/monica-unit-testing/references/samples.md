# Monica Testing Samples

Use these projects as structural references:

- `src/Testing/Monica.Testing`
  - Host-owned scenario factory and application lifetime
  - Raw Building Block fast-path fixture
  - Result assertions and deterministic boundary doubles
- `src/Testing/Monica.Testing.Persistence`
  - Repository fixtures, SQLite and real-provider selection, transactional execution and outbox helpers
- `tests/Test.Monica.Hosting`
  - Core module-system, result, DI, locker, service-discovery, and state-store tests
- `tests/Test.Monica.Jobs`
  - JobScheduler and Seeder module composition, provider, facade, validator, and full-host scenario tests
- `tests/Test.Monica.UI`
  - UI foundation tests (`Foundation/`) and companion bUnit component and page-shell suites (`JobScheduler/`, `SignalR/`, `Repository/`, etc.)
- `tests/Test.Monica.Analyzers`
  - Raw Roslyn `GeneratorDriver` coverage for `Monica.Generators` (`AutoController/`) and source-level `Monica.BuildingBlocks.CodeAnalysis` tests
  - Same-compilation binding, diagnostics, incremental determinism, and no-file-write assertions

## Recommended First Targets

For infrastructure modules:

- module composition or runtime registration behavior
- public facade behavior
- one stable provider, validator, or support type
- one full-host ownership scenario when the module participates in host lifecycle

For UI modules:

- module registration or dependency behavior
- one stable component
- one page-shell state
- one pure support or mapping type

For source generators:

- one exact happy-path generated surface
- one same-compilation dependency scenario
- invalid-input diagnostics rather than runtime fallbacks
- repeated-run determinism and no-file-write coverage

## Reuse Guidance

- Put shared infrastructure in the [matching toolkit](../SKILL.md#persistence-scenarios); keep scenario data and service-specific doubles local.
- Copy only the structure of a relevant sample. Choose direct, raw Building Block, full-host, or bUnit boundaries independently for each behavior.
- Use the `monica-application-unit-testing` skill for business-service project layout and scenario-host templates.
