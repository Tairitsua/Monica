# Capture callers and select an authority

Caller identity and routing do not authorize a handler. See [Web access control](../../monica-infra-web/references/access-control.md) for authentication, claims, permissions and CORS.

## Carry trusted context into Local execution

`AddApplication()` supplies a scoped `Monica.Application.Abstractions.IApplicationCallerContext` backed by the current principal. `AddApplicationUI()` uses the circuit's live authentication state during Interactive Server calls; prerender, HTTP and background callers keep their native principal. A custom caller implements `GetPrincipalAsync(CancellationToken)` in the caller scope and must tolerate concurrent calls. Do not reconstruct identity or tenant membership from a request DTO.

An outer Local call captures the principal before opening a fresh operation scope. Use caller-scoped `IApplicationOperationContributor` implementations to initialize trusted application context in that scope before handler resolution. Do not retain its provider or detach work. Nested calls inherit the operation principal, including Independent children. Await each call; the enclosing identity is restored on exit. A Local principal is not a remote credential.

## Route through a product authority

In `builder.AddMonica(...)`, select one scoped policy and an optional named HTTP provider:

```csharp
monica.AddApplicationInvocation()
    .UseAuthorityPolicy<OrderAuthorityPolicy>()
    .ConfigAuthorityHttpClientProvider<PrimaryHttpProvider>("primary");
```

Implement `Monica.Application.Invocation.Abstractions.IApplicationInvocationAuthorityPolicy.ResolveAsync` using `context.Operation` and trusted deployment settings. Remote-only `context.HandlerType` is null. Never accept caller-selected destinations, dispatch from the policy or retry on failure.

- `null` preserves [placement](invocation.md#application-hosts-placement-and-authority), not necessarily Local execution. Configure the ordinary HTTP provider for remote owners.
- `new ApplicationInvocationDestination(appId, "primary")` forces HTTP even to the same logical AppId. Omit the key for the ordinary provider. Required roles still fix the AppId.
- Check provider, role and [transaction participation](invocation.md#transaction-participation) on rejection. Never fall back locally.

## Scope one authority decision

`context.EnterLocalScope` can open an `IDisposable` lease around awaited Local dispatch. Match only that request. Each child resolves its own authority and may inherit a preference, not a bypass. `context.ConfigureRemoteRequest` stamps only the new outbound message, after transaction admission, even when placement selected HTTP. Never mutate or replay an outer request. Background calls may have no `HttpContext`. Verify any routing proof at the receiver before skipping a second decision.

## Authenticate the receiving transport

Restrict network reachability, admit the calling service, then authorize the business principal. Register a host policy alongside AutoControllers:

```csharp
builder.Services.AddScoped<IInternalApplicationOperationAdmissionPolicy, TrustedPeerAdmission>();
```

Implement `AdmitAsync(HttpContext)` (`ValueTask<bool>`, `Monica.WebApi.AutoControllers`) using a verified peer or operation-bound service credential. Missing policy or rejection returns 403 before binding; admitted quarantined roles return 503. Preserve caller identity, `ExecutionAuthorizationMetadata` and handler authorization.
