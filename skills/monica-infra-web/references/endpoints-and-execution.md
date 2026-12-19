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

For `orders/{id}`, use a key that round-trips as one URL segment. A business number such as `AC/42` can be accepted in JSON yet fail a later lookup even when the slash is escaped. Keep arbitrary business numbers in the body or query and use a stable route key. If clients supply that key, validate it before reserving stock or writing data.

Simple types include strings, primitive numbers, booleans, characters, enums, `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly` and nullable equivalents. Converters only parse values. Query and form fields accept wire or CLR names. Repeat keys for simple collections.

Constraint misses return 404. Invalid bound values produce a 400 envelope before pipeline authorization and validation. For cookie-authenticated forms, require antiforgery metadata and configure antiforgery middleware.

## Role-owned endpoint admission

`UseMonica()` runs application transport admission immediately after routing and before normal post-routing middleware, including Antiforgery. An inactive role responds with 404. A locally active role in quarantine responds with a 503 envelope for admitted requests and records a [quarantined HTTP request](../../monica-infra-observability/references/opentelemetry-metrics.md#application-role-isolation). Quarantine affects new admissions and allows active executions to finish.

A remote-capable API method has an internal `POST /_monica/internal/v1/{operationId}` receiver excluded from OpenAPI. A separate `[PublicHttp]` binding on the handler can expose the same operation publicly. `[LocalOnly]` excludes both. Internal receivers return 403 without an [admission policy](../../monica-infra-execution/references/caller-context-and-authority.md#authenticate-the-receiving-transport). Authorize the caller independently of service admission.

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
