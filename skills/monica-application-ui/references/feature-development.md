# Application UI Feature Development

Place a user task under `Presentation/{Product}.UI/Features/{Feature}`. Start with a page and add components, state or form models only when they own meaningful behavior. A page owns view-local state; a circuit-scoped service is appropriate only for deliberately shared state. Do not retain backend operation services in either owner.

## Protect a Product page and command

Start with the [Orders host rules and handler permissions](../../monica-infra-web/references/access-control.md#declare-and-enforce-a-permission). Register the [Product assembly](../../monica-infra-ui/references/application-hosting.md#register-a-product-assembly) and [generated clients](application-invocation.md#same-process-interactive-server). This fragment assumes an order selection, a localizer `L` and an `ApproveAsync` event handler.

```razor
@page "/orders/approval"
@using Monica.Core.Authorization
@using Monica.UI.Authorization
@using Platform.Protocol.Domains.Ordering
@attribute [RequirePermission("Orders.View")]
@inject IOrderingCommandApi orders

<MoAuthorize Permission="Orders.Approve">
    <button type="button" disabled="@isSubmitting" @onclick="ApproveAsync">@L["Orders:Approve"]</button>
</MoAuthorize>
```

`Orders.View` gates direct and interactive entry. `MoAuthorize` controls button visibility. [Submit the command](#submit-an-application-operation) in `ApproveAsync`. Verify [page admission](../../monica-infra-ui/references/shell-and-access.md#operational-page-access-and-error-boundaries) and direct calls. Anonymous visitors cannot enter, viewers can read but cannot approve, and approvers can do both.

## Submit an application operation

Use the `long` ID and `Task<Result>` from `$monica-application-building-blocks` → `references/templates/operation.md#approve-an-order`.

```csharp
var result = await orders.ApproveOrderAsync(orderId, cancellationToken);
if (result.IsSuccess())
{
    selectedOrder = null;
}
else
{
    message = result.Message;
}
```

Import `Monica.Core.Results`. For `Result<T>`, [check the payload](../../monica-infra-execution/references/results.md#reading-and-forwarding) before updating the view. Preserve failed drafts and show field errors. Never expose reserved diagnostics or raw exceptions.

Keep partial values, selections and localized validation in a form model. Map it to the request on submit. The application validates input DTOs recursively with DataAnnotations and `IValidatableObject`. Enforce business rules in the backend.

Block duplicate submissions. Never write on initialization, prerender or reconnect. Allow for prerender and interactive reads. [Bind work to page lifetime](../../monica-ui-development/references/blazor-best-practices.md#22-bound-async-work-to-the-component-lifetime). After cancellation check whether a write committed before retrying.

## Compose the Product page

Use native Blazor `@page` routes and register the presentation assembly through `AddUIHost`.

Product owns navigation, scroll geometry, typography and controls. Start with native markup, local assets and `.razor.css`. For a partial numeric value use the [numeric draft example](../../monica-ui-development/references/native-controls.md#preserve-an-editable-numeric-draft). Add [headless interaction](../../monica-ui-components/references/primitives.md) only when needed. This document provides no Console theme, dialog outlets or implicit shell dimensions.

Keep resources at the presentation project root in `Localization/`. Use `$monica-ui-localization` → `references/localization-guide.md#register-a-resource` for registration and validation.

Verify refresh of an unlisted route, theme/overlay behavior after switching layouts, narrow screens, failed submits, and navigation during a pending read. Application behavior tests use real host composition and operation scopes; component rendering tests remain opt-in.

## Copy the Ordering example

`examples/Monica.ReferenceApplication/src/Presentation/Monica.Reference.UI` uses `InputApproveOrder` and `Result<OrderDto>`. Its command declares no approval permission. For restricted approval use the [protected example](#protect-a-product-page-and-command).

| Task | Source and dependencies | Behavior to preserve |
| --- | --- | --- |
| Load and approve orders | `Features/Orders/Pages/OrdersPage.razor` and its isolated CSS. Use `Monica.Application.UI` and the application's published Ordering contracts. | Call `IOrderingCommandApi` and `IOrderingQueryApi` through their generated clients. Keep failure messages, duplicate-submit protection and cancellation on exit. |
| Create a draft | The page's native form and `Features/Orders/Models/CreateOrderForm.cs`. Keep [`DraftNavigation` from `Monica.UI.Host`](../../monica-infra-ui/references/application-hosting.md#protect-unsaved-changes) in `Layout/OrderingLayout.razor`. | Key the form by the draft instance and keep `data-mo-draft` on that stable region. Clear it only after successful creation. |
| Review a draft | `Features/Orders/Components/OrderReviewDrawer.razor` and its isolated CSS. Add `Monica.UI.Primitives` for the picker and dialogs. To omit them, remove the drawer tag, its namespace import, the two component files and the package reference. | Supply a fresh authorized list on refresh. Wait for `CommitRequested` to capture a valid selection. Confirm the exact order before invoking approval. Clear a withdrawn choice. |

Use a Razor class library, embed `Localization/**/*.json`, and register `OrderingUIResource`. Copy the layout and `wwwroot/ordering-palette.css`. Adjust the namespace, contract imports and `_content/<package-id>/ordering-palette.css` together. Import the component, routing, Web event and localization namespaces from the sample's `_Imports.razor` explicitly. See how the host composes [generated application calls](application-invocation.md), `AddApplicationUI()`, the Product assembly, layout and stylesheet in `examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api/Composition/ReferenceApplicationComposition.cs`. The separate diagnostic registrations are optional. Enable `GenerateDocumentationFile` on assemblies that supply XML documentation to OpenAPI.

Use the [primitive contracts](../../monica-ui-components/references/primitives.md) for selection and dismissal. The repository's `eng/verify-ui-example.py` packages an isolated copy with changed markup, a new palette and a business click listener on the picker. Its browser check creates, selects, cancels, approves and reloads an order.
