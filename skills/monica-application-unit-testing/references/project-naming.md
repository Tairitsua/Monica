# Application test project ownership and naming

A runnable application test project is named `Test.{ProductionProjectName}`, using the exact stem and casing of the production `.csproj` that owns the behavior being protected. Domain/role ownership remains stable when deployments combine, split, or move roles between AppIds; test names follow that ownership.

## Select the owner

| Protected behavior | Production owner | Test project example |
| --- | --- | --- |
| Entities, domain rules, repositories, persistence mappings, or domain-owned passive synchronization | Domain core | `Test.Domains.User` |
| Commands, queries, role-owned HTTP adapters, subscriptions, jobs, or workers | Role implementation | `Test.Roles.User`, `Test.Roles.User.Realtime` |
| Published DTOs, request contracts, or serialization rules owned by shared contracts | Protocol project | `Test.Platform.Protocol` |
| Shared technical behavior or product infrastructure adapters | Exact shared library | `Test.Platform.Foundation`, `Test.Platform.Infrastructure` |
| Actual executable composition, provider selection, startup inputs, local profile, generated manifest, role activation or ingress wiring | Business host and its Composition folder | `Test.Product.Host` |
| Presentation behavior, when UI tests are explicitly requested | Actual UI project | `Test.Product.UI` |
| Migration behavior or a tool's own behavior | Actual migration or tool project | `Test.Migrations.DomainUser`, `Test.MigrationRunner` |

Create a project when it has real tests. Let the assertion choose the owner. A role test may load a host, use HTTP and exercise several collaborating domains. Put the scenario under the initiating role and test each participant's own invariants separately. Only executable composition and activation belong to the host. Test references grant no production dependencies.

## Project identity and layout

Keep the directory name, `.csproj` stem, `AssemblyName`, and `RootNamespace` equal to the complete test project name. Prefer SDK defaults when they already produce that identity. Namespaces below the root follow the test folders. Preserve the production project's spelling, including specialized role segments and casing.

Use the repository's test root, such as `tests/` or `src/Tests/`. Keep runnable projects flat beneath it:

```text
src/Tests/
  Test.Domains.User/
    Test.Domains.User.csproj
    Entities/
    Repositories/
  Test.Roles.User/
    Test.Roles.User.csproj
    Commands/
    Queries/
    Factories/
    TestDoubles/
  Test.Roles.User.Realtime/
  Test.Platform.Infrastructure/
  Test.Product.Host/
```

Mirror production features and follow the [test naming rules](standards.md). Keep factories, builders, doubles and data local to their tests. Preserve a suffix like `Api` only when present in the production name. Run direct, hosted and database scenarios together under the same owner. Select external dependencies through test configuration or traits.

## Shared test support

Move genuinely shared support to a library such as `Platform.Testing`. Reuse `Monica.Testing` or `Monica.Testing.Persistence` as appropriate. Keep component fixtures in the UI suite. Production projects never reference test support. Runnable test projects never reference one another.

## Migrate existing projects

Group tests by the behavior they protect. Move or merge classes with the same owner. Align project identity, namespaces, solution entries, references, friend assemblies, discovery settings, CI selectors and commands together. Preserve production identities, `REQ` traits and [BuildingBlock links](standards.md#trait-rules). Compare discovered cases across renames and run the affected suites. Explain every missing or skipped case.
