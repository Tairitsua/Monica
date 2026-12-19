# UI module placement and page decomposition

Put reusable infrastructure in `Monica.{Name}` and its Blazor presentation in `Monica.{Name}.UI` beside it in the same `src/<Pillar>/` directory, with `RootNamespace` matching the package ID for new libraries. The shared `Monica.UI.Console` library keeps the `Monica.UI` root namespace. Only UI libraries and executable hosts select UI packages. `eng/check-ui-dependencies.py` checks the restored graph of every solution project. Keep non-UI runtime libraries and their tests free of `Monica.UI.*` and `Monica.*.UI` dependencies. The reference application test suite exercises the UI host. Outside `tests/`, the checker also rejects the Razor SDK, `.razor` files and direct UI references in non-presentation projects.

Product pages use `Monica.UI.Host`, with optional `Monica.UI.Primitives`. Workbenches reference `Monica.UI.Console` and contribute pages without requiring a navigation Shell. Select `Monica.UI.Content` explicitly for Markdown. A workbench consumed solely as a host UI feature can ship as one UI package with its supporting services.

## Split by responsibility

Keep routes in `Pages/` and resources in `Localization/` at project level. A single workbench uses `Components/`, `Dialogs/`, `Models/`, `State/` and `Support/` directly under the project as needed. Composite packages group these folders by feature, for example `Monica.Core.UI.ModuleSystem.State`. Independent workbenches in one package can own their own `Pages/`, as in `Monica.DevOps.UI`. Use `Module{Name}UI`, `Add{Name}UI()` and `{Name}[Action]Page`. The project name already identifies UI ownership. Keep public routes, permissions, localization keys and message topics independent of type names.

`Monica.UI.Host` owns documents and browser lifetimes in `Monica.UI.Hosting`, page catalog and router in `Monica.UI.Routing`, and admission in `Monica.UI.Authorization`. `Monica.UI.Console` owns `Monica.UI.Shell`. Keep workbench navigation optional. `Monica.Utilities.UI` is a stable workbench in `src/DevOps/` with no dependency on the Labs runtime.

| Responsibility | Placement |
| --- | --- |
| Read route parameters and compose a user task | A page. Give independent tasks their own routes and preserve the exact selection ID across them. |
| Present a section, handle interaction or show a dialog | `Components/` or `Dialogs/`. Pass data and callbacks through parameters and `EventCallback`. Reuse content states from `$monica-ui-components` → `references/content-states.md` for repeated loading and empty views. |
| Share evidence, selection, computed guards or ordered transitions | `State/` with an explicit [lifetime owner](page-state-pattern.md). Keep simple local state in the component. |
| Format values or coordinate UI-only behavior | `Support/`. Reuse public infrastructure models and inject runtime Facades directly. Introduce a UI model only for presentation-specific data. |

Base extraction on independent responsibilities and lifetimes. A page's size, field count or use of cancellation can prompt a review. See [Repository and Scheduler examples](refactoring-examples.md).
