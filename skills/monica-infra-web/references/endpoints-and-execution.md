# Publish and diagnose HTTP endpoints

Register `monica.AddApplicationEndpoints()` to publish operations from the application model. `AddWebApi()` includes this module. Declare `[PublicHttp]` with the complete public route on the implementation method. Commands and queries use one public action per handler. A resource groups simple HTTP actions for one subject. See [invocation](../../monica-infra-execution/references/invocation.md) for caller registration and placement.

```csharp
[Tags("Orders")]
internal sealed class ResourceOrder(IRepositoryOrder repository) : ResourceService
{
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "orders/{id}")]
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

The generator derives a public binding from implementation parameters. A typed handler may also have an independent internal RPC binding. RPC uses the API's named arguments and ignores the public route, verb and query layout.

| Source | Rule |
| --- | --- |
| Route | Each placeholder needs a same-named simple parameter, ignoring case. Use whole segments like `{id:guid}`, `{culture=en-US}` or a final `{page?}`. Final string catch-alls escape slashes (`{*path}`) or preserve them (`{**path}`). Complex segments fail compilation. |
| Query | GET/DELETE accept individual simple parameters or one expanded DTO. For POST queries set `Binding = ApiRequestBinding.Query`. |
| Body | POST/PUT/PATCH accept at most one JSON input, including arrays. Wrap simple parameters. Route values never overwrite JSON. |
| Form | Use `Binding = ApiRequestBinding.Form` on HTTP-only methods with one form DTO, `IFormFile`, file array or `IFormFileCollection`. |

`UpdateAsync(Guid id, RenameOrder input, CancellationToken ct)` on `PUT orders/{id:guid}` reads only `input` from JSON. Omit empty DTOs. Trailing cancellation receives `RequestAborted`.

Simple types include strings, primitive numbers, booleans, characters, enums, `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly` and nullable equivalents. Converters only parse values. Query and form fields accept wire or CLR names. Repeat keys for simple collections.

Constraint misses return 404. Invalid bound values produce a 400 envelope before pipeline authorization and validation. For cookie-authenticated forms, require antiforgery metadata and configure antiforgery middleware.

## Role-owned endpoint admission

`UseMonica()` runs application transport admission immediately after routing and before normal post-routing middleware, including Antiforgery. An inactive role responds with 404. A locally active role in quarantine responds with a 503 envelope for admitted requests and records a [quarantined HTTP request](../../monica-infra-observability/references/opentelemetry-metrics.md#application-role-isolation). Quarantine affects new admissions and allows active executions to finish.

A typed API method generates a POST receiver under `/_monica/internal/v1/{operationId}` and stays out of public OpenAPI unless the method is local-only, in which case no receiver is mapped. Register one scoped `Monica.WebApi.ApplicationEndpoints.IApplicationOperationAdmissionPolicy` for transport authentication or host policy. Its `GetRejectionStatusAsync` receives the HTTP context, logical operation, selected binding and cancellation token. Return null to admit or a 4xx/5xx status to refuse. Inspect headers and connection metadata at this boundary. Compare `binding == operation.InternalRpcBinding` to check the selected route on dual bindings. Reject internal calls without verified service identity and operation audience. Missing policy returns 403 for internal calls. Service admission and caller authorization are independent. When a host policy transfers a verified transport decision into execution, implement `EnterExecutionScope(invocationId)` to bind that decision to the admitted invocation's lifetime.

Application endpoints carry `ApplicationOperationEndpointMetadata`. Optional framework endpoints use `WithMonicaEndpoint()` and follow the framework port policy. See [API visibility](api-documentation-and-visibility.md).

## Response shapes

| Operation return type | HTTP projection |
| --- | --- |
| `Task<Result>` or `Task<Result<T>>` | Standard JSON envelope and mapped HTTP status |
| `Task<Result<FileDownload>>` | File attachment on success, JSON envelope on failure |
| `IAsyncEnumerable<T>` | Bare JSON array with the request scope and cancellation retained during enumeration |
| `Task<IResult>` | Explicit ASP.NET Core result for an HTTP-only operation |

The generator rejects automatic stream transactions, including inherited settings and the command default. Authorization and validation precede stream creation. Pipeline timing ends when the method returns the iterator. Validate column choices before returning it.

Create downloads with `FileDownload.FromBytes(bytes, contentType, fileName)` or `FileDownload.FromStream(stream, contentType, fileName)` from `Monica.Application`. Position seekable streams at the beginning and transfer ownership to the HTTP response.

Inspect operation bindings and role placement first when a URL is missing. For authorization, validation or transaction behavior, inspect the [execution pipeline plan](../../monica-infra-execution/references/execution-pipeline.md).
