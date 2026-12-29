---
name: monica-architecture
description: Design or review Monica framework module boundaries, public and internal layers, provider placement, feature folders, module kinds, and Blazor page decomposition. Use for framework structure rather than consumer setup.
---

# Monica Module Architecture

Choose boundaries from the capability being built. Apply `$monica-coding-standards` to responsibility ownership, abstraction choices, and supported behavior. Start with a few root layers; introduce feature folders when independent subdomains emerge. Keep `Modules/Module{Name}.cs` focused on module strategy, options, registration, dependencies, and DI. Keep project-level localization markers and JSON in `Localization/`, including in feature-oriented projects.

The host-facing path is `Minimal API, UI, or diagnostic tools → Facade → internal Service → Provider`. Facades live in the infrastructure module, expose `Result`/`Result<T>` where the public boundary uses result envelopes, and stay thin; UI and AI/diagnostic consumers share the same read-only Facades and snapshots rather than maintaining parallel collectors. Other modules use public `Abstractions/` and `Models/` rather than another module's Facade. Internal services use ordinary .NET returns and exceptions; providers implement replaceable infrastructure strategies rather than business orchestration. Public developer-facing attributes belong in `Annotations/`. See [module-layout.md](references/module-layout.md) for folder and visibility decisions, and `$monica-development` for runtime registration and result semantics.

Every module derives from `MonicaModule<TOptions>`. `IUIModule` identifies UI composition, `IWebModule` identifies middleware or endpoint contributions, and `IWebHostRequiredModule` identifies an intrinsic web-host requirement. These are independent decisions. For an opt-in web feature, the selecting registration extension calls `RequireWebHost(reason)`. Use `ModuleWebStage.BeforeRouting` for middleware before route matching and `ModuleWebStage.AfterAuthorization` for ordinary middleware after authorization. Reserve admission, authentication and authorization for modules that own those steps.

For a Blazor workbench, choose the [UI package and page boundaries](references/ui-layout.md) and the [owners of state and asynchronous work](references/page-state-pattern.md). See [Repository and Scheduler examples](references/refactoring-examples.md) for concrete splits. Use `$monica-ui-development` for component implementation, `$monica-ui-localization` for resources and `$monica-opentelemetry` for metrics.
