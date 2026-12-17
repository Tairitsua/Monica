# Verify Monica documentation claims

Inspect the owning project's `.csproj` for package identity and its `Modules/Module{Name}.cs` for public registration, module dependencies, option defaults, and required features. For the relevant claim, inspect public `Abstractions/`, `Annotations/`, `Models/`, `Facades/`, `Events/`, `Exceptions/`, and extensions. Check any paired UI module separately.

For operation guidance, inspect the `[ApplicationContract]` or `[OperationGroup]` declaration, method intent and exposure, generated binding, and receiving host's `AddApplicationEndpoints()` and role placement. Verify an internal receiver's admission policy separately from operation authorization. For public HTTP, confirm the mapped verb, route, binding, response projection and OpenAPI visibility. Use an exported operation manifest or a generated-source test when the exact identity or binding matters.

Check a candidate example against current source and, when useful, a compiling sample or test. Existing docs and README text are secondary evidence. Before delivery, confirm registration names, defaults, required setup, package identity, operation exposure, destination path, and any locale counterpart affected by a public contract change.
