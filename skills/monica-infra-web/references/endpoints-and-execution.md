# Publish and diagnose HTTP endpoints

Register `monica.AddApplicationEndpoints()` to publish operations from the application model. `AddWebApi()` includes this module. Declare transport on a method using `[PublicHttp]`, `[InternalOperation]`, or `[LocalOnly]`. Cross-role callers share an `[ApplicationContract]` interface. A role's `[OperationGroup]` also supports HTTP methods owned by that role. See [invocation](../../monica-infra-execution/references/invocation.md) for caller registration and placement.

```csharp
[OperationGroup("orders", Tags = ["Orders"])]
internal sealed class OperationOrders(IRepositoryOrder repository)
{
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "{id}")]
    public async Task<Result<OrderSummary>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var order = await repository.FindAsync(id, cancellationToken);
        return order is null
            ? Result.Failure<OrderSummary>("Order not found.", ResultStatus.NotFound)
            : Result.Success(new OrderSummary(order.Id, order.Title));
    }
}
```

## Request binding

Each HTTP binding selects its verb, root-relative path and input source. A group prefix applies to the group's HTTP-only methods. By default GET and DELETE use query binding and other verbs use JSON. Select `ApiRequestBinding.Form` explicitly for uploads. A published contract with several HTTP bindings must select one canonical outgoing binding.

Route placeholders match scalar parameter names or a scalar property on the input DTO, ignoring case. An explicit scalar owns its placeholder on an HTTP-only method. Scalar HTTP-only parameters outside the route use query values and honor declared defaults. JSON DTO binding overlays route-owned fields before deserializing, so a caller can omit those fields from the body. Query and form DTO properties use the configured JSON field names or CLR names. Query and form collections of scalar values use repeated keys. Form files use ASP.NET Core `IFormFile` or `IFormFileCollection`. A trailing `CancellationToken` receives `HttpContext.RequestAborted`.

The transport creates a safe result envelope for invalid binding input. The request then runs through the operation pipeline, including authorization and application validation. ASP.NET Core endpoint metadata remains available for explicit antiforgery requirements. Put such requirements on form endpoints exposed to cookie-authenticated callers and configure the host's antiforgery middleware.

## Role-owned endpoint admission

`UseMonica()` runs application transport admission immediately after routing and before normal post-routing middleware, including Antiforgery. An inactive role responds with 404. A locally active role in quarantine responds with a 503 envelope for admitted requests and records a [quarantined HTTP request](../../monica-infra-observability/references/opentelemetry-metrics.md#application-role-isolation). Quarantine affects new admissions and allows active executions to finish.

`[InternalOperation]` maps under `/_monica/internal/v1/{operationId}` and stays out of public OpenAPI. Register one scoped `Monica.WebApi.ApplicationEndpoints.IApplicationOperationAdmissionPolicy` for transport authentication or host policy. Its `GetRejectionStatusAsync` receives the HTTP context, logical operation, selected binding and cancellation token. Return null to admit or a 4xx/5xx status to refuse. Inspect headers and connection metadata at this boundary. Missing policy returns 403 for internal calls. Service admission and caller authorization are independent. When a host policy transfers a verified transport decision into execution, implement `EnterExecutionScope(invocationId)` to bind that decision to the admitted invocation's lifetime.

Application endpoints carry `ApplicationOperationEndpointMetadata`. Optional framework endpoints use `WithMonicaEndpoint()` and follow the framework port policy. See [API visibility](api-documentation-and-visibility.md).

## Response shapes

| Operation return type | HTTP projection |
| --- | --- |
| `Task<Result>` or `Task<Result<T>>` | Standard JSON envelope and mapped HTTP status |
| `Task<Result<FileDownload>>` | File attachment on success, JSON envelope on failure |
| `IAsyncEnumerable<T>` | Bare JSON array with the request scope and cancellation retained during enumeration |
| `Task<IResult>` | Explicit ASP.NET Core result for an HTTP-only operation |

Create downloads with `FileDownload.FromBytes(bytes, contentType, fileName)` or `FileDownload.FromStream(stream, contentType, fileName)` from `Monica.Application`. Position seekable streams at the beginning and transfer ownership to the HTTP response.

Inspect operation bindings and role placement first when a URL is missing. For authorization, validation or transaction behavior, inspect the [execution pipeline plan](../../monica-infra-execution/references/execution-pipeline.md).
