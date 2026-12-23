# Database Isolation

Reference and import `Monica.Testing.Persistence` for the database helpers. For isolated repository tests, dispose `DbContextFixture<TDbContext>` after use; `UseSqliteInMemory()` can exercise relational behavior without a full host. Choose a host-owned scenario instead when proving registration, execution, commit or delivery. Arrange, act and assert across separate scopes.

## Default SQLite Scenario

Register the production context with `AddRepository().AddDbContext` first, then call `services.UseTestDatabase<TContext>()` in the factory’s `ConfigureServices`. This replaces provider options while retaining the production context, provider, repository and transaction registration.

A host-owned keeper connection preserves a uniquely named in-memory SQLite database. Each operation resolves a fresh context and connection. A scoped `ITestApplicationInitializer` creates the schema before startup. Register dependent initializers after the database setup. Disposing the scenario releases the database; another scenario never shares it.

Arrange with `SeedAsync<TContext,TResult>`, save explicitly and pass keys across scopes. Exercise the [actual entry point](templates.md), then inspect committed state in `VerifyAsync<TContext>`. Use a fresh scope for each retry. Only the transaction owner can establish rollback.

Supply required EF options/interceptors using UseTestDatabase's configureOptions callback. Do not replace IDbContextProvider with a semantically different test implementation.

## Real Provider

Use `UseRealTestDatabase<TContext>((services, options) => ...)` when provider-specific SQL, transaction isolation or sharding is part of the assertion. This helper replaces options only; it does not create or clean schema.

Use unique database/schema names, keep credentials outside source control, and dispose resources with the scenario. If isolation is impossible, serialize only tests sharing that named resource. SQLite success does not validate ShardingCore or production-dialect behavior.

## Multiple Contexts

Seed and verify by explicit context type. Test the production operation's [context selection](../../monica-infra-persistence/references/transactions.md#domain-defaults-and-shared-connections). For a repository callback with multiple write contexts, pass explicit `UnitOfWorkScopeOptions` to `ExecuteAsync`. Several contexts can share one local transaction only through the same DbConnection instance and provider. The ordinary SQLite scenario helper gives contexts separate connections and does not imply multi-context atomicity.

Independent stores and shards require a separately designed consistency workflow, not sequential commits.
