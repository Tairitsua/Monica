# Explicit result envelopes

Use `Monica.Core.Results` at application and Facade boundaries. Return `Result` without a payload or `Result<T>` for a declared payload. They implement `IResultEnvelope` separately; there are no conversion operators. Internal services use ordinary return values and exceptions.

## Constructing an outcome

Use the factories on the non-generic `Result` type. A success factory's argument is always data, including a string. Set a human-readable message separately.

```csharp
Result saved = Result.Success().WithMessage("Saved.");
Result<string> token = Result.Success("token-value");
Result<OrderDto> order = Result.Success(orderDto);
Result<OrderDto> created = Result.Created(orderDto);
Result accepted = Result.Created();
Result rejected = Result.Failure("The order is closed.", ResultStatus.Conflict);
Result<OrderDto> missing = Result.Failure<OrderDto>("Order not found.", ResultStatus.NotFound);
Result<OrderDto?> optional = Result.Success<OrderDto?>(null);
```

`Success` sets status 200; `Created` sets 201. The no-data factories initialize `Message` to the empty string, and the data factories initialize it to null. `Failure` defaults to `BadRequest` (400); it requires a defined failure status and throws `ArgumentOutOfRangeException` for `Unknown`, success statuses, or undefined values. `ResultStatus` is the supported HTTP outcome whitelist. Express detailed reasons with `ResultErrorCodes` instead of inventing statuses.

A default-constructed envelope starts at `Unknown`. Returning it or an undefined status from an application operation raises `InvalidOperationException` regardless of tracing. A Shared call inside an active unit of work propagates the exception to its owner. At the outer API boundary, the default exception handler maps it to `InternalError`. Return a defined failure from `Result.Failure` for a business rejection.

## Reading and forwarding

`IsSuccess()` accepts 200 and 201. `IsFailure()` accepts the defined failure statuses. Both throw `InvalidOperationException` for `Unknown` or undefined statuses. There are no `out` extraction overloads. Classification does not promise a non-null payload: `Data` remains nullable, and optional data should be expressed with `Result<T?>`.

Declare optional data as `Task<Result<T?>>` on the contract and implementation. Keep the envelope non-null. Generated clients preserve payload nullability across assembly boundaries. Nullability annotations do not change CLR type identity or the JSON envelope.

```csharp
var lookup = await orders.FindAsync(id, cancellationToken);
if (lookup.IsFailure())
    return Result.FromFailure<OrderSummary>(lookup);

var order = lookup.Data
    ?? throw new InvalidOperationException("A successful order lookup must include an order.");
return Result.Success(new OrderSummary(order.Id, order.Name));
```

Handle an allowed absence explicitly instead of throwing. A producer promising required data must supply it; callers must not turn an absent required payload into invented success data. An unexpected contract defect belongs to the host exception policy.

Return an existing envelope directly when its type matches. Use `Result.FromFailure(source)` or `Result.FromFailure<T>(source)` when forwarding failure to a different result shape. These preserve status, the exact message, and all metadata, including error origin, but do not copy data. They reject a null source with `ArgumentNullException` and a success or invalid source status with `InvalidOperationException`; they never invent a failure from a successful outcome. Preserve a meaningful failure report deliberately:

```csharp
Result<ValidationReport> rejected = Result
    .Failure("Review the rejected changes.", ResultStatus.Conflict)
    .WithData(report);

Result withoutReport = rejected.WithoutData();
Result<OrderSummary> forwarded = Result.FromFailure<OrderSummary>(rejected);
```

For a different report schema, map the report explicitly and attach it with `WithData`. `Result.WithData<T>(data)` and `Result<T>.WithoutData()` create a new envelope while preserving classification, message, and metadata. They copy the top-level metadata dictionary and share the nested metadata objects. `WithMessage<TSelf>(message)` changes the same receiver and preserves its concrete type. There is no automatic payload erasure or cross-generic conversion.

## Pagination and aggregation

Return `Task<Result<Page<T>>>` from a paginated query operation. Construct and forward outcomes with the ordinary `Result` factories.

```csharp
Result<Page<OrderDto>> page = Result.Success(
    new Page<OrderDto>(totalCount: 42, items: orders, currentPage: 2, pageSize: 10));
Result<Page<OrderDto>> empty = Result.Success(new Page<OrderDto>(0, []));
Result<Page<OrderDto>> rejected = Result.Failure<Page<OrderDto>>("Invalid filter.");
Result<Page<OrderDto>> forwarded = Result.FromFailure<Page<OrderDto>>(lookup);
```

Page properties follow the host's JSON naming policy. Pass null for an unknown total. The optional `currentPage`, `pageSize` and `cursor` default to null. `HasNext` is null unless the current page, total count and a positive page size are known. Cursor-based clients follow the supplied cursor.

By default an empty success has `totalCount: 0` and `items: []`. Failures have null page data, serialized as `"data": null` or omitted according to host policy. Use `ToBulkResult` to aggregate multiple results.

## Error and transport boundaries

The serialized envelope uses `message`, `status`, `metadata`, and, for generic results, `data` under the repository's camelCase policy.

The debugger displays a bounded snapshot. Use `Monica.Core.Diagnostics.DiagnosticFormatter.Format(value)` for similar local inspection. The formatter can truncate values and mark cycles. Use the configured JSON serializer for transport and persistence.

`metadata.error` is reserved for one `ResultError` contract with a stable code, nonempty origin trace, optional logical service/operation, and bounded request field errors. Capture the trace once at the owning boundary. Keep exception text, stack traces, request/response dumps, and call chains in operator diagnostics; public failures get safe application messages. Unexpected defects should reach the host handler. A Facade that deliberately catches an exception logs it under host policy and returns a safe failure. Caller cancellation propagates; it is not a failed business result.

Return the envelope directly from [application operations](../../monica-infra-web/references/endpoints-and-execution.md). The endpoint projects the HTTP response. For a custom Minimal API, call `result.GetResponse()` to obtain an `IResult`. `Application:DebugMode` controls whether reserved diagnostic metadata may be exposed; ordinary hosts strip it. Configure top-level field names through `monica.AddResultEnvelope().UseResultFieldNames(...)` only when the host needs a different wire convention.

For [remote calls](invocation.md), only a matching HTTP status and envelope preserve the application failure. A timeout does not tell you whether a command committed. Inspect [exception evidence](exception-diagnostics.md) before deciding whether another attempt is safe.

A returned failure does not request rollback. For rollback with a public reason, let a `BusinessException` escape the owner. If callers must never commit after catching the exception, [abort the owning transaction](../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort).
