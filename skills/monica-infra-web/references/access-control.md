# Configure permissions, authentication and CORS

## Choose a host rule

`AddApplication()` and `AddWebApi()` include authorization. Worker hosts can use the same kernel. Choose authentication separately. Inside `builder.AddMonica(...)`, enable only the declared permissions the host needs.

```csharp
monica.AddAuthorization(auth =>
{
    auth.ForOperational().RequireAuthenticated();
    auth.ForOperational().Where(p => p.Traits.HasFlag(PermissionTraits.Destructive)).Deny();
    auth.ForGroup(JobSchedulerPermissions.Group).RequirePolicy("Operators");
    auth.For(JobSchedulerPermissions.ViewSensitive).RequirePolicy("Administrators");
});
```

Import `Monica.Modules`, `Monica.Core.Authorization` and `Monica.Core.Authorization.Models`. Register the two static policies with `builder.Services.AddAuthorization(...)` before startup. For a public local demo, scope an explicit rule to its permission, for example `monica.AddAuthorization(a => a.For("Swagger.View").AllowAnonymous())`.

- A matching `Deny(reasonCode)` takes priority. Otherwise, exact names outrank a group, then a filtered scope, then a scope default. Both `ForOperational()` and `ForApplication()` support `Where`. A tie at the winning tier fails startup. Only the winning rule contributes requirements.
- An unmatched permission is denied in every environment. Development logs one setup warning for each fully unconfigured operational group. An explicit denial returns Forbidden even for anonymous callers through the permission authorizer and execution pipeline. An unconfigured permission still yields Unauthorized for an anonymous caller. Explicit denials take safe message keys. Keep policy and requirement details out of responses.
- `RequirePolicy` expands a static ASP.NET Core policy at startup. Names under `monica:perm:`, missing policies and policies specifying HTTP authentication schemes are invalid. A custom policy provider must resolve the generated names. `AllowAnonymous()` creates a successful native requirement and leaves every other authorization requirement in force.
- `RequireGrant()` requires authentication and a successful `PermissionGrantRequirement`. Register native `AuthorizationHandler<PermissionGrantRequirement>` implementations as `IAuthorizationHandler`. Call `context.Succeed(requirement)` on a grant and return on a miss so another handler can grant. With no grant the request fails. Use `AddRequirement` and `AddResourceRequirement<T>` for additional mandatory checks. Both accept a requirement or a per-permission factory.
- The optional `Monica.Authority` extension `monica.AddAuthorization(...).AddPermissionBits<MyPermission>("permissions")` registers the bit checker and a grant handler. Use exact, case-sensitive enum member names for this handler. Numeric values, padded names and comma-separated combinations never grant a permission. It reads the evaluated principal. Use `IPermissionBitChecker<TEnum>` separately for data-scope queries.

## Declare and enforce a permission

Declare business permissions and choose rules in each host that checks them. Use the host's single `AddMonica` callback without creating a module. This example assumes authentication with role claims. Any signed-in user can view orders. Only an approver can approve them.

```csharp
builder.Services.AddAuthorization(options =>
    options.AddPolicy("OrderApprovers", policy => policy.RequireAuthenticatedUser().RequireRole("Approver")));

builder.AddMonica(monica =>
{
    monica.AddAuthorization(auth =>
    {
        auth.AddPermissions("Orders", PermissionScope.Application, p =>
        {
            p.Read("Orders.View");
            p.Execute("Orders.Approve");
        });
        auth.For("Orders.View").RequireAuthenticated();
        auth.For("Orders.Approve").RequirePolicy("OrderApprovers");
    });
});
```

Import `Monica.Core.Modularity.Extensions`, `Monica.Modules` and `Monica.Core.Authorization.Models` in the host. In the role, import `Monica.Core.Authorization` and apply `[RequirePermission("Orders.Approve")]` to the `ApproveOrderAsync` implementation in `CommandHandler<IOrderingCommandApi>`. Protect the read operation with `[RequirePermission("Orders.View")]`. See `$monica-application-building-blocks` → `references/templates/operation.md#approve-an-order`.

The execution pipeline checks the handler class and entry method for Local and HTTP calls. The generator rejects authorization and transaction attributes on application contracts and their methods. `[AllowAnonymous]` skips execution authorization. Combining it with `[RequirePermission]` fails startup.

Names are case-insensitive across the host. For a permission already declared by a module, configure only the host rule. Conflicting declarations fail startup. Use `.WithDescription("Permissions:View", typeof(OrderResource))` on a declaration for a localized description. Inspect `IPermissionCatalog.Permissions` and `Policies` for declarations and compiled diagnostics.

For page and button checks see `$monica-infra-ui` → `references/shell-and-access.md#operational-page-access-and-error-boundaries`. For caller identity see `$monica-infra-execution` → `references/caller-context-and-authority.md#carry-trusted-context-into-local-execution`.

## Attribute a write

Use scoped `ICallerPrincipalResolver.GetPrincipalAsync(ct)` to await the current interactive identity. Authorize and record the same principal for each operation. `CallerIdentity.FromPrincipal(principal)` in `Monica.Core.Identity` reads the first authenticated identity. It uses `AuthorityClaimTypes.UserId` (`uid`), then `NameIdentifier` or `sub`, and prefers the nickname for display. The shared claim names ship in `Monica.Core` under `Monica.Authority.Identity.Models`. An anonymous principal supplies no user ID. This projection grants no access. Managed configuration writers already capture it on the server.

## Authorize a loaded resource

When the decision needs an order, declare `p.Write("Orders.Delete", PermissionTraits.Destructive).RequiresResource<Order>()` and configure its host rule. A host can also elevate `.SupportsResource<Order>()` to required with `AddResourceRequirement<Order>(...)`. Required resources preclude `[RequirePermission]` for that permission. Inject scoped `IPermissionAuthorizer` in the handler or facade and check the loaded order on every call before returning protected data or mutating state.

```csharp
var decision = await authorizer.AuthorizeAsync("Orders.Delete", order, ct);
if (!decision.IsAllowed) return decision.ToFailure();
```

Use `ToFailure<T>()` for typed results. A missing or incompatible resource fails the native policy and the authorizer. `EvaluateAvailabilityAsync` returns `RequiresResource` only when supplying a resource could decide access. Denied and unconfigured rules return `Denied` even before selection. The compiled resource mode still applies to endpoint validation.

## Protect a mapped endpoint

On a host-owned Minimal API endpoint use `.RequirePermission("Orders.View")` for a resource-free check. For a loaded resource use `.AuthorizeInFacade("Orders.Delete")`. This records ownership only. The facade must [enforce access](#authorize-a-loaded-resource).

Monica validates operational endpoint contracts at startup. Routes contributed with `MonicaModule.UseEndpoints` inherit `OperationalAccessContract`. Each must explicitly declare `.RequirePermission(...)`, `.AuthorizeInFacade(...)` or `.AllowAnonymous()`. A generic authentication requirement is insufficient. Separately mapped operational downloads, exports and OpenAPI documents carry the same marker. Health probes, Shell redirects, static assets and ordinary host routes remain outside this check.

## Configure JWT and CORS independently

Reference `Monica.Authority` explicitly when a host uses Monica JWT authentication or permission-bit handlers; `Monica.Application` and `Monica.WebApi` do not pull it transitively. Call `monica.AddAuthentication(...)` for JWT bearer validation. Set `Issuer`, `Audience` and a stable, host-owned `Secret`. Use non-blank ASCII without trailing NUL characters and at least 128 bits of entropy for HMAC signing. Only Development permits the placeholder. Query-string tokens require explicit `AllowQueryStringAccessTokens(pathPrefixes)` for narrow transport paths such as a WebSocket hub.

Use `IAccessTokenIssuer` for access alone or `IJwtAuthManager.GenerateTokens` for a pair. Expiry is UTC. Refresh sessions belong to one running host. Pair issuance removes expired sessions once per active minute. `ISystemUserManager` reuses each configured account's token for half its lifetime. Select a host-owned system account catalog with `AddAuthentication(...).ConfigSystemUser(MyAccounts.Worker)`. The default account is registered only when the host supplies no catalog. Keep account definitions fixed while the host runs.

With no default challenge or forbid scheme, the middleware returns 401 or 403 directly. Monica envelope endpoints receive a safe result. Configured schemes keep their challenge headers, redirects and responses. A nonexistent explicit scheme is a configuration error.

Configure CORS through ASP.NET Core. It requires no Monica authentication package. Choose trusted browser origins explicitly. Register the policy before building the app and place `UseCors` before authentication at the [host middleware boundary](../../monica-infra-hosting/references/host-composition.md#place-native-middleware).

```csharp
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins("https://frontend.example")
    .AllowAnyHeader()
    .AllowAnyMethod()));

builder.AddMonica(monica => monica.AddApplicationEndpoints());
var app = builder.Build();
app.UseMonica(pipeline => pipeline.AfterRouting(http => http.UseCors()));
app.MapMonica();
```

Port and application admission can terminate a request before CORS runs. A cross-origin client may therefore see a CORS error instead of a rejection such as a quarantined role's 503. If the host owns authentication, explicitly call `http.UseAuthentication()` inside `BeforeAuthorization` after CORS and before identity enrichment. Omit that call when using `monica.AddAuthentication(...)`.

For endpoint visibility, see [API documentation and visibility](api-documentation-and-visibility.md).
