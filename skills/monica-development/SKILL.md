---
name: monica-development
description: Implement or refactor Monica framework modules, registration, discovery, diagnostics, Facades, result envelopes, and hosted services. Use for module internals; application consumers use the matching monica-infra skill.
---

# Monica Framework Development

Apply `$monica-coding-standards`. For a new module start with [registration and lifecycle](references/registration-runtime.md#declare-a-module) and [package layout](../monica-architecture/references/module-layout.md). For independently published packages use `$monica-third-party-module-development`. For domain and role callbacks see [application registrations](references/registration-runtime.md#compose-application-registrations).

`IUIModule`, `IWebModule`, and `IWebHostRequiredModule` express separate facts. Implement `IWebModule` for actual endpoint or middleware contributions, and use named `ModuleWebStage` boundaries. A UI-only composition module can be `IUIModule` without a web marker. An opt-in web feature should add its requirement through registration rather than make the entire module web-host-only.

For custom envelope contracts and serialization boundaries, read [result-envelope extensions](references/result-type-guide.md). For public outcome construction and forwarding, use `$monica-infra-execution` → `references/results.md`. For background work using `MoBackgroundService` or `CoordinatedLeaderService`, read [hosted-service-guide.md](references/hosted-service-guide.md).

For provider setup, follow the owning `monica-infra-*` skill. Use [C# contracts](../monica-coding-standards/references/csharp-contracts.md) for XML documentation, registration extensions, options and other developer-facing APIs.

For the pure `ChangeEntry` / `ChangeChain` model, deterministic replay, and generated typed change data, read [change tracking](references/change-tracking.md). Persistence, aggregate concurrency, and side effects remain application responsibilities.
