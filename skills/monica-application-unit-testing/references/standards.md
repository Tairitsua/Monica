# Application testing standards

Start with the [production owner](project-naming.md). Use `{TypeUnderTest}Tests` and `Method_WhenCondition_ShouldExpectation`. Name a factory `{Boundary}TestApplicationFactory` and its field `_factory`. Keep assertions in tests and fixtures stateless.

## Factory rules

Reuse a repository factory or derive from `MonicaTestApplicationFactory<TDiscoveryAnchor>` in `Monica.Testing.Hosting`. Reference production Web packages explicitly for endpoint tests. Add `Monica.Testing.Persistence` for [database scenarios](database-isolation.md).

1. Supply host inputs through `ConfigureHost`. The discovery anchor contributes only its own assembly. Override `TypeDiscoveryAssemblies` for all needed production assemblies, including the actual host manifest, local domains and roles, Protocol and any catalog.
2. Reuse production composition in `ConfigureMonica`, including placement and providers appropriate to the scenario. Keep discovery in the factory.
3. Override `ConfigureServices` for stable replacements. Call the base method to retain the default seams. Supply per-test changes through `CreateAsync(seams => ...)` before build.
4. Create one application per scenario. `ITestApplicationInitializer` instances run in registration order in a shared scope disposed before middleware, endpoint mapping and startup. Failed initialization fails creation.
5. The default `ConfigureApplication(WebApplication app)` calls `UseMonica` and `MapMonica`. Override it to share the production [middleware and endpoint composition](../../monica-infra-hosting/references/host-composition.md#place-native-middleware). Call each exactly once across the override and any base call.

## Scenario rules

`app.CreateScope(token)` creates an ordinary child scope over the fixed service graph. Dispose each scope before its application. Use `app.ModuleSnapshots` to inspect composition. For operations, [exercise the published entry](templates.md) and verify persisted outcomes separately. Never share a built provider or application between scenarios.

Run isolated scenarios in parallel. Give external resources unique names. Serialize only tests requiring the same resource when isolation is impossible.

## Replacement rules

Keep domain logic, repositories, audit policy, authorization and the pipeline real when they determine the outcome. Supply deterministic clocks, user and tenant identities, random or ID inputs as appropriate. Replace external stores, HTTP peers, event transports and provider options at their boundaries. Keep mutable doubles local to a scenario.

## Fast path

Use `BuildingBlockFixture<TBuildingBlock>.Builder().WithSubstitute<TCollaborator>(out var collaborator).Build()` for explicit collaboration. A raw fixture proves only the target's behavior with those collaborators. Use a scenario host for discovery, generated dispatch, options, transactions and lifecycle.

## Trait rules

Use constant, nonempty values. Replace the example ID with the actual allocated requirement ID.

```csharp
[Trait("REQ", "<requirement-id>")]
[Trait("BuildingBlock", "src/Domains/Ordering/Roles.Ordering/Roles.Ordering.csproj::Roles.Ordering.Commands.CommandHandlerApproveOrder")]
public sealed class ApprovalScenarioTests { /* Tests for this requirement. */ }
```

- Declare the governing `REQ` on the class. Add method traits for additional requirements exercised by that method. Check the selected count and outcome with `dotnet test --filter "REQ=<requirement-id>"` before claiming coverage.
- Use `BuildingBlock` with `<workspace-relative-project.csproj>::<runtime-key>` when the test class name cannot identify exactly one building block. Explicit links take precedence over name inference.
- Class traits apply to every test. Method-level links stay paired with their method. A building block association alone supplies navigation and implies no requirement coverage.
