# Application Presentation Specification

Application UI is the presentation boundary of the existing DDD application. It follows its use-case vocabulary and ownership; it does not duplicate backend entities, repositories, or DomainServices in a frontend domain layer. A deployment decision and a project-reference decision are independent: one process can host a business UI and an operational cockpit with distinct navigation.

## Default solution layout

The default profile is Interactive Server Blazor. Extend the unified domain/role application with one presentation library per product, not one library per domain:

```text
src/
├── AppHost/Product.Web/
│   ├── Product.Web.csproj
│   ├── Program.cs
│   ├── Composition/              # Host module/provider and UI-shell choices
│   └── App.razor                 # Optional host-owned document root
├── Presentation/Product.UI/
│   ├── Product.UI.csproj         # Razor class library
│   ├── Layout/                  # Product layout and navigation
│   ├── Features/
│   │   └── Work/
│   │       ├── Pages/
│   │       ├── Components/
│   │       ├── State/
│   │       └── Models/          # Form and display models
│   ├── Components/              # Shared within this product
│   ├── Localization/
│   └── wwwroot/
├── Domains/                     # Domain cores and domain-owned role libraries
└── Shared/
    ├── Platform.Infrastructure/ # Only when product technical code has shared owners
    ├── Platform.Protocol/
    │   └── PublishedLanguages/DomainDelivery/{Requests,Models}/
    ├── Platform.Foundation/ # Optional independent helpers
    └── Platform.Testing/        # Optional shared test support
```

Create only useful folders. Host names are illustrative; an existing executable need not be renamed. A thin document/router is host composition. Product layout, navigation, pages and state belong in the presentation library. Modules are optional infrastructure composition mechanisms, never prerequisites for business pages. A host with no `.razor` files must set `RequiresAspNetWebAssets` to `true` to include the Blazor startup script; see [host composition](../../monica-infra-ui/references/application-hosting.md).

| Owner | Allowed application references |
| --- | --- |
| AppHost | Its adopted backend composition and product presentation |
| Presentation | Platform.Protocol and selected Monica UI/component packages |
| Backend projects | The unified domain/role dependency graph |

The explicit new edges are `AppHost -> Presentation` and `Presentation -> Platform.Protocol`. Presentation must not reference `Domains.*`, `Roles.*`, backend Infrastructure implementations, or host composition. Backend projects must not reference presentation. Public CLR visibility does not authorize consuming entities, DbContexts, repositories or handler implementations from UI. Protocol carries contracts without provider/UI registration or environment files; whole-host UI choices remain in Composition.

The Interactive Server profile does not establish WebAssembly compatibility for every published contract dependency. A browser client requires a compatible contract closure or generated DTO/client boundary. A separate server UI uses generated application APIs; it does not load remote backend implementations. An admitted server can invoke `[ApplicationOperation]` across hosts. Never distribute internal service credentials to a browser. Browser-facing REST calls require `[HttpEndpoint]` and their own authorization. Do not add a BFF, client-abstraction project or independent deployment without an actual consumer need.

## Ownership

Organize UI features by user tasks, even when a task displays several bounded contexts. UI owns selection, filters, form drafts, loading state, display mapping, layout and navigation. Protocol owns stable command/query and result contracts. Keep UI-only validation messages, localized display text and component references out of Protocol.

A business decision or atomic cross-context operation remains a backend use case. Several UI commands commit separately; sequencing them in a component does not create one transaction. Domain invariants remain on their natural domain owners.

Reuse Monica's foundation for themes, icons, browser preferences and overlays. `ModuleUIHost` owns hosting and route discovery; `ModuleShellUI` is optional operational navigation. Product pages can use their own layout while registered diagnostic destinations use the Shell. Native `@layout` takes precedence. Providers belong once above the router, not in each layout.

Inspect presentation projects, routes and host configuration for the current composition. Record a project-specific UI convention only when it changes how future features are implemented. See the reference application in the Monica checkout (`examples/Monica.ReferenceApplication/README.md`) for a working composition without business UI modules.
