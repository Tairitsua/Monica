# Authorize business operations

## Choose the source of grants

| Application need | Start with |
|---|---|
| A few fixed roles | An ASP.NET Core policy with `RequireRole` and [a host rule](access-control.md#declare-and-enforce-a-permission) |
| Business roles with editable grants | Role membership and named permissions, projected to one claim per grant |
| A large, stable catalog with frequent membership checks | [Indexed permission bits](permission-bit-authorization.md) |
| Revocation on the next operation | A scoped grant handler reading current permissions |
| Access to one order or a tenant’s rows | A resource requirement for individual objects and a scoped query for lists |

Keep stable names such as `Orders.Approve` in the application contract. Store user-to-role assignments and role-to-permission grants in the application. Resolve the union for the current subject and tenant on sign-in. Deduplicate with ordinal comparison and emit one `new Claim("permission", name)` per allowed operation. A display label, a role name and a menu entry have separate meanings. Never accept grants from a submitted form.

## Configure a host

Copy this example into an ASP.NET Core host with Monica application support. Call `OrderAccess.Configure(builder)` before building. When the host already calls `AddMonica`, merge the registrations into that callback. Configure a trusted authentication scheme separately. A host accepting multiple issuers must restrict the identities and claim issuers eligible to supply grants.

```csharp
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

public static class OrderAccess
{
    public static void Configure(WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<IAuthorizationHandler, OrderGrantHandler>();
        builder.AddMonica(monica => monica.AddAuthorization(auth =>
        {
            auth.AddPermissions("Orders", PermissionScope.Application, orders =>
            {
                orders.Read("Orders.View");
                orders.Write("Orders.Approve");
            });
            auth.ForApplication().RequireGrant();
        }));
    }
}

public sealed class OrderGrantHandler : AuthorizationHandler<PermissionGrantRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, PermissionGrantRequirement requirement)
    {
        var permission = requirement.Permission;
        if (permission is { Scope: PermissionScope.Application, Group: "Orders" } &&
            context.User.Identities.Any(i => i.IsAuthenticated && i.HasClaim("permission", permission.Name)))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
```

Use `[RequirePermission("Orders.Approve")]` on the resource-independent application operation. A reader with only `Orders.View` must receive a denial for approval even if the UI displays the button. Test anonymous, reader and approver identities through the same operation used by local and HTTP callers. The reference application's `OrderingGrantHandler` and `RoleSplit` example demonstrate a worker calling a protected query in both placements.

## Keep the decision current

- A [JWT](jwt-authentication.md) carries a snapshot. Rebuild the claims on refresh. For immediate revocation, replace the claim handler for the affected group with a scoped handler that reads grants by trusted subject, tenant and permission name. Multiple handlers can satisfy the same requirement independently. A second handler that simply withholds success cannot withdraw an earlier grant.
- When an operation needs an order, load it within the caller's tenant, then pass that object and the same principal to `IPermissionAuthorizer.AuthorizeAsync`. An exact rule replaces the scope default. Repeat `RequireGrant()` on that rule before `AddResourceRequirement<Order>(...)` when both are required. See [rule selection and resource checks](access-control.md).
- Scope list queries before paging, totals or export. UI visibility is a convenience. Recheck access on the server for every command and query.
