# Monica testing standards

## Layout

Use `tests/Test.Monica.{Suite}/` for runnable suites grouped by pillar and `tests/Fixtures/` for shared non-runnable fixtures. Mirror source folders. Name classes `{TypeName}Tests` and methods `Method_WhenCondition_ShouldExpectation`. Prefer public contracts. Keep any indispensable `InternalsVisibleTo` limited to the owning test assembly.

Use xUnit v3, AwesomeAssertions, NSubstitute with its analyzer and the repository coverage configuration. Keep scenario-specific doubles and data in the suite. In `src/Testing/`, put reusable host helpers, assertions and seams in `Monica.Testing` and EF helpers in `Monica.Testing.Persistence`. Keep UI helpers in the UI test suite. Runtime suites stay independent of presentation packages. Reference Web packages explicitly when testing endpoints.

## Scenario ownership

Use `MonicaTestApplicationFactory<TDiscoveryAnchor>` for real composition. Reuse the factory, create one application per scenario and dispose child scopes before the application. Test registration through resulting dependencies, options, DI resolution or module snapshots.

- Configure host inputs in `ConfigureHost` and modules in `ConfigureMonica`. Override `TypeDiscoveryAssemblies` when the anchor assembly is insufficient.
- Put stable replacements in `ConfigureServices`, calling the base implementation to keep default seams. Pass scenario-specific replacements to `CreateAsync`. Both apply before the host is built.
- After build, `ITestApplicationInitializer` instances run in order in one scope disposed before middleware, mapping and startup. `CreateScope` borrows the fixed graph. Never copy it into a second root provider.
- Override `ConfigureApplication(WebApplication app)` when a scenario needs host middleware or routes. The default composes `UseMonica` and `MapMonica` once after initialization. A replacement must preserve that sequence.
- Use `scope.ExecuteRecurringJobAsync<TJob>(instanceId)` from `Monica.Testing.Hosting` for a recurring attempt through the host pipeline. The test owns the scope and token. Exercise the scheduler itself when the assertion depends on a lease, retries or durable history.
- Exercise typed operations through scoped domain APIs and HTTP bindings through the test server. The generated binding activates the implementation privately.

## Persistence scenarios

Import `Monica.Testing.Persistence`. Dispose `DbContextFixture<TDbContext>` after isolated repository tests. Use a real scenario host for transactions, activation or delivery.

Keep production context registration. `UseTestDatabase<TContext>` supplies a SQLite schema initializer and a separate database per scenario and context type with fresh scoped connections. With `UseRealTestDatabase` the caller owns schema setup and cleanup.

Seed with `SeedAsync<TContext,TResult>` and an explicit save. Seeding suppresses entity projections. Act through the actual operation or use `ExecuteAsync` for a repository callback requiring `IUnitOfWorkManager`. Inspect committed data with `VerifyAsync<TContext>`. Keep audit policy and control its time, identity and ID inputs.

- Test returned failures and handled exceptions separately from escaping exceptions and explicit aborts, including after an early flush. Retry in a fresh scope. See `$monica-infra-persistence` → `references/transactions.md#business-outcomes-and-explicit-abort`.
- For multiple participants, verify selection and final flush of the primary context that owns Inbox and Outbox rows. Inspect generated keys and immutable payloads after commit. Use the real scoped bus, replace `IEventTransport` for recording, and call `DrainOutboxAsync<TContext>` to test delivery, retry identity and Inbox uniqueness.

## Raw building blocks

`BuildingBlockFixture<TBuildingBlock>` constructs a target in a small DI scope with logging. `WithBuildingBlock<TService, TImplementation>()` shares one scoped implementation across both service types. Use `WithInstance` for explicit doubles. This fixture cannot establish discovery, host ownership, pipeline behavior or lifetime guarantees.

## Source-generator isolation

Use `Microsoft.CodeAnalysis.CSharp` in `tests/Test.Monica.Analyzers`. Keep tests that need real EF types in `tests/Test.Monica.Web`.

1. Reference the generator as a test dependency. Construct in-memory `CSharpCompilation` inputs with explicit metadata references and language version. Run the incremental generator through `CSharpGeneratorDriver`.
2. Assert diagnostics and the updated compilation. For operations, exercise domain API ownership across roles, handler signature matching, stable IDs, independent internal RPC and public HTTP bindings, parameter sources, cancellation, result projections and invalid declarations. Include `[LocalOnly]` and attempts to bypass generated dispatch.
3. Repeat with identical inputs and compare hint names, source and diagnostics. Keep generation free of file writes. Use MSBuild integration only for build, packaging or export behavior.

## Isolation and parallelism

Run independent scenarios in parallel. Keep mutable doubles scenario-local and allocate unique ports, database names, directories, topics and queues. Serialize only a documented shared resource that cannot be isolated. Exercise two simultaneous hosts when changing composition, logging ownership, discovery or singleton lifetimes.

## Core assertions

- Assert `Result` status, message and data independently, especially string data, allowed nulls, Created responses and forwarded failure metadata. See `$monica-infra-execution` → `references/results.md`.
- Use `Monica.Testing.Time.ControllableTimeProvider` for worker deadlines. Await `WaitForTimerAsync` before advancing. `Advance` delivers due timers in order, `AdvanceAfterPause` models delayed delivery and `AdjustWallClock` changes only wall time. Await explicit worker or store barriers to observe asynchronous continuations. See `tests/Test.Monica.Hosting/Locker/Leases/LeaseCoordinatorTests.cs`.
- For log assertions, inject `FakeLogger<T>` from `Microsoft.Extensions.Diagnostics.Testing`. Use `NullLogger<T>.Instance` for direct construction when logging is irrelevant. Keep assertions independent of diagnostic xUnit output.

## UI verification

Use browser smoke checks for UI changes. Add bUnit tests only on explicit request. Test observable behavior such as authorization, retirement of pending work, preserving state after failure or keeping credentials out of markup. Leave layout, CSS classes, resource keys and visual composition to browser checks.
