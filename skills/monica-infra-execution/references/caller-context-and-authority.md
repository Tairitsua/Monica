# Capture callers and select an authority

Use `IApplicationCallerContext` to supply the trusted principal entering a Local operation. Use `IApplicationInvocationAuthorityPolicy` only to choose a product-specific destination before normal [operation placement](invocation.md#application-hosts-placement-and-authority). Neither grants permission to run a handler. For HTTP authentication, claims, authorization and CORS see [Web access control](../../monica-infra-web/references/access-control.md).

## Carry trusted context into Local execution

`AddApplication()` supplies a scoped `Monica.Application.Abstractions.IApplicationCallerContext` backed by the current principal. `AddApplicationUI()` uses the circuit's live authentication state during Interactive Server calls; prerender, HTTP and background callers keep their native principal. A custom caller implements `GetPrincipalAsync(CancellationToken)` in the caller scope and must tolerate concurrent calls. Do not reconstruct identity or tenant membership from a request DTO.

An outer Local call captures the principal before opening a fresh operation scope. Use caller-scoped `IApplicationOperationContributor` implementations to initialize trusted application context in that scope before handler resolution. Do not retain its provider or detach work. Nested calls inherit the operation principal, including Independent children. Await each call; the enclosing identity is restored on exit. A Local principal is not a remote credential.

## Route through a product authority

In the host's `builder.AddMonica(...)` callback, select one scoped policy and, if needed, a named HTTP provider. These types are product implementations:

```csharp
monica.AddApplicationInvocation()
    .UseAuthorityPolicy<OrderAuthorityPolicy>()
    .ConfigAuthorityHttpClientProvider<PrimaryHttpProvider>("primary");
```

Implement `Monica.Application.Invocation.Abstractions.IApplicationInvocationAuthorityPolicy.ResolveAsync` using validated `context.Operation` ownership and trusted deployment policy. `context.HandlerType` is null for remote-only operations; a rule must still apply without loading that implementation. Do not accept caller-selected destinations, execute the request in the policy or retry after failure.

- Return `null` to preserve normal placement. This does not force Local execution.
- Return `new ApplicationInvocationDestination(appId, "primary")` to force HTTP through that configured provider, even for the same logical AppId in a different scope. Omit the key to use the ordinary API provider. A required role still fixes the destination AppId.
- Configure the ordinary HTTP provider for normally remote operations as well. If dispatch fails before sending, check provider selection, required-role ownership and [transaction participation](invocation.md#transaction-participation); do not bypass authority by falling back locally.
