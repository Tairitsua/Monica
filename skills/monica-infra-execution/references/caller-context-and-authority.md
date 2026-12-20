# Capture callers and select an authority

Caller identity and routing do not authorize an operation. See [Web access control](../../monica-infra-web/references/access-control.md) for authentication, claims, permissions and CORS.

## Carry trusted context into Local execution

`AddApplication()` supplies scoped `Monica.Core.Identity.ICallerPrincipalResolver` and default `ICurrentUser` (`CurrentUser` from `Monica.ApplicationModel`) without requiring `Monica.Authority` or JWT packages. Await `GetPrincipalAsync(ct)` for the live caller. An explicit `CallerPrincipalScope.Use(principal)` takes precedence, including an anonymous identity. The active interactive circuit uses its current authentication state. HTTP and prerender use `HttpContext.User`. Background work without a trusted caller is anonymous. The synchronous `ICurrentUser` view is anonymous while interactive authentication is pending.

Use the singleton `CallerPrincipalScope` only in a trusted adapter. It clones the principal and restores the previous value on disposal. Never reconstruct a caller or tenant membership from request DTOs. `AddApiClient()` works without JWT. The optional `IOutboundCredentialProvider` supplies credentials per request. Monica JWT authentication forwards an inbound bearer credential when available. Background work must explicitly supply a service credential when remote access requires one.

An outer Local call captures the principal before opening a fresh operation scope. Use caller-scoped `IApplicationOperationContributor` implementations to initialize trusted application context in that scope before resolving the implementation. Do not retain its provider or detach work. Nested calls inherit the operation principal, including Independent children. Await each call; the enclosing identity is restored on exit. For a remote generated API call, the invoker exposes the active circuit principal through `CallerPrincipalScope.Current` while awaiting the HTTP request. An existing explicit scope wins. Provide an `IOutboundCredentialProvider` that can obtain a trusted credential for that caller without resolving a circuit service from the pooled HTTP handler. A principal alone cannot authenticate a remote request.

For an audit entry, capture the live caller once at the operation boundary. `CallerIdentity.FromPrincipal(principal)` supplies an ID and display name from the same authenticated identity. Resolve it again for the next operation, including consecutive edits in a long-lived circuit. See [claim selection](../../monica-infra-web/references/access-control.md#attribute-a-write). Managed configuration edits and rollbacks already record that caller.

## Route through a product authority

In `builder.AddMonica(...)`, select one scoped policy and an optional named HTTP provider:

```csharp
monica.AddApplicationInvocation()
    .UseAuthorityPolicy<OrderAuthorityPolicy>()
    .ConfigAuthorityHttpClientProvider<PrimaryHttpProvider>("primary");
```

Implement `Monica.Application.Invocation.Abstractions.IApplicationInvocationAuthorityPolicy.ResolveAsync` using `context.Operation` and trusted deployment settings. Remote-only `context.Operation.Binding?.ImplementationType` is null. Never accept caller-selected destinations, dispatch from the policy or retry on failure.

- `null` preserves [placement](invocation.md#application-hosts-placement-and-authority), not necessarily Local execution. Configure the ordinary HTTP provider for remote owners.
- `new ApplicationInvocationDestination(appId, "primary")` forces HTTP even to the same logical AppId. Omit the key for the ordinary provider. Required roles still fix the AppId.
- Check provider, role and [transaction participation](invocation.md#transaction-participation) on rejection. Never fall back locally.

For a fixed contract with `LocalWhenAvailable`, inject `IApplicationModel model` and use the existing deployment map. Limit the override to the operation that needs its owner. This example uses the ordinary provider and leaves all other calls to placement.

```csharp
var operation = context.Operation;
ApplicationInvocationDestination? destination =
    operation.OperationId == "Shop.Query.GetPrice" && !model.IsRoleActive(operation.RoleId)
        ? new(model.ResolveRoleAppId(operation.RoleId))
        : null;
return ValueTask.FromResult(destination);
```

## Scope one authority decision

`context.EnterLocalScope` can open an `IDisposable` lease around awaited Local dispatch. Use the provided invocation ID to match this call. Each child resolves its own authority and may inherit a preference, not a bypass. `context.ConfigureRemoteRequest` stamps only the new outbound message, after transaction admission, even when placement selected HTTP. Never mutate or replay an outer request. Background calls may have no `HttpContext`. Verify any routing proof at the receiver before skipping a second decision.

## Authenticate the receiving transport

Restrict network reachability, admit the calling service, then authorize the business principal. Register a host policy alongside `AddApplicationEndpoints()`.

```csharp
builder.Services.AddScoped<IApplicationOperationAdmissionPolicy, TrustedPeerAdmission>();
```

Implement `IApplicationOperationAdmissionPolicy.GetRejectionStatusAsync` (`Monica.WebApi.ApplicationEndpoints`). Verify the peer or an operation-bound service credential using transport metadata before reading the body. Return a 4xx or 5xx denial status or `null` to admit. Check `binding == operation.InternalRpcBinding` even when the same operation has a public route. Internal receivers return 403 without a policy. Admitted quarantined roles return 503. Keep caller authentication and operation authorization in force. Use `EnterExecutionScope` when the host needs a lease bound to the admitted invocation ID.
