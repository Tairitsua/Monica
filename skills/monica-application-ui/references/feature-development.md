# Application UI Feature Development

Place a user task under `Presentation/{Product}.UI/Features/{Feature}`. Start with a page and add components, state or form models only when they own meaningful behavior. A page owns view-local state; a circuit-scoped service is appropriate only for deliberately shared state. Do not retain backend operation services in either owner.

## Submit a business request

Inject the generated domain interface, such as `IOrderingCommandApi`, and submit a Protocol request through its named operation.

```csharp
var result = await commands.ApproveOrder(
    new CommandApproveOrder(orderId), cancellationToken);
if (result.IsSuccess())
{
    selectedOrder = result.Data;
}
else
{
    message = result.Message;
}
```

Import `Monica.Core.Results` for result extensions. Show structured field errors from the result contract when present. Never render reserved diagnostics or raw exceptions to users. A failed result must not silently clear the form or show a success notification.

Use UI form models for partial input, selections, draft values and localized validation. Map them to stable requests only at submission. Keep business rules in backend use cases; page-level checks improve feedback without replacing server authorization or validation.

Disable duplicate submissions while an owned write is pending. Do not write during initialization, prerendering or reconnect. Initialize reads deliberately, and account for prerender/interactive initialization. Retire owned loads when navigating away: cancel, observe completion, and avoid updating disposed UI. When requests can overlap, use cancellation/version ownership so stale reads cannot overwrite current selection. Cancellation cannot undo an already committed command; do not automatically replay it.

## Compose the Product page

Use native Blazor `@page` routes. Register the presentation assembly through `AddUIHost`. No Shell entry or UI module is required. For example, `@attribute [Authorize(Policy = "Editors")]` on a page uses the host's registered policy on direct and interactive entry. See `$monica-infra-ui` → `references/shell-and-access.md` for policy, alias and resource rules. Authorize each handler independently.

Product owns navigation, scroll geometry, typography and controls. Start with native markup, local assets and `.razor.css`. For a partial numeric value use the [numeric draft example](../../monica-ui-development/references/native-controls.md#preserve-an-editable-numeric-draft). Add [headless interaction](../../monica-ui-components/references/primitives.md) only when needed. This document provides no Console theme, dialog outlets or implicit shell dimensions.

Resources live at the presentation project root `Localization/`. The host registers them with `AddLocalization(options => options.AddResource<ProductResource>())`; no business UI module is necessary. A page can inject its resource directly without registering a navigation label. Shared mechanics and resource validation remain in the existing UI skills.

Verify refresh of an unlisted route, theme/overlay behavior after switching layouts, narrow screens, failed submits, and navigation during a pending read. Application behavior tests use real host composition and operation scopes; component rendering tests remain opt-in.

## Copy the Ordering example

In a Monica source checkout, start in `examples/Monica.ReferenceApplication/src/Presentation/Monica.Reference.UI`. The application owns the copied files and can change their markup and styles independently of package upgrades.

| Task | Source and dependencies | Behavior to preserve |
| --- | --- | --- |
| Load and approve orders | `Features/Orders/Pages/OrdersPage.razor` and its isolated CSS. Use `Monica.Application.UI` and the consuming application's generated Ordering protocol. | Run through the generated query and command APIs. Keep failure messages, duplicate-submit protection and cancellation on exit. |
| Create a draft | The page's native form and `Features/Orders/Models/CreateOrderForm.cs`. Keep [`DraftNavigation` from `Monica.UI.Host`](../../monica-infra-ui/references/application-hosting.md#protect-unsaved-changes) in `Layout/OrderingLayout.razor`. | Key the form by the draft instance and keep `data-mo-draft` on that stable region. Clear it only after successful creation. |
| Review a draft | `Features/Orders/Components/OrderReviewDrawer.razor` and its isolated CSS. Add `Monica.UI.Primitives` for the picker and dialogs. To omit them, remove the drawer tag, its namespace import, the two component files and the package reference. | Supply a fresh authorized list on refresh. Wait for `CommitRequested` to capture a valid selection. Confirm the exact order before calling the existing approval handler. A withdrawn choice cannot be approved. |

Use a Razor class library, embed `Localization/**/*.json`, and register `OrderingUIResource`. Copy the layout and `wwwroot/ordering-palette.css`. Adjust the namespace, generated protocol imports and `_content/<package-id>/ordering-palette.css` together. Import the component, routing, Web event and localization namespaces from the sample's `_Imports.razor` explicitly. `AddApplicationUI()`, `AddUIHost(...)`, the application assembly, default layout and Product stylesheet are composed in `examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api/Composition/ReferenceApplicationComposition.cs`. The separate diagnostic registrations are optional. The protocol generator reads endpoint summaries from XML documentation. Enable `GenerateDocumentationFile` in that project.

Use the [primitive contracts](../../monica-ui-components/references/primitives.md) for selection and dismissal. The repository's `eng/verify-ui-example.py` packages an isolated copy with changed markup, a new palette and a business click listener on the picker. Its browser check creates, selects, cancels, approves and reloads an order.
