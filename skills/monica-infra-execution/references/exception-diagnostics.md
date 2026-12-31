# Exception response diagnostics

Use `BusinessException` from `Monica.Core.ExceptionHandling.Exceptions` to reject an operation with a caller-safe message. The status defaults to `BadRequest`. For a known conflict, let the exception escape the [transaction owner](../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort).

```csharp
throw new BusinessException("Stock is reserved.", ResultStatus.Conflict);
```

The default handler maps `DisplayMessage` and `ResultStatus` to the failure envelope. Keep technical context in the optional `technicalDetail` argument. The exception's own `Message` includes that context for logs. Only forward downstream text explicitly approved for callers. For EventBus retries see `$monica-infra-messaging` → `references/event-bus.md#processing-retries-and-dead-letters`.

`AddExceptionHandling()` registers the exception service and configured mappers on both Generic Host and Web hosts. For a custom mapping, implement `IExceptionResponseMapper` and call `AddExceptionHandling().AddExceptionMapper<TMapper>()`. The Web host owns the HTTP middleware. The [debug policy](../../monica-infra-hosting/references/debug-mode.md) defaults to `false` in all environments.

## Validation rejections

`AddApplication()` validates inputs before handler execution. A `RequestValidationException` carries the original `ValidationErrors`. For HTTP callers the mapper flattens nested results into `metadata.error.fields` with JSON member paths such as `items[1].name`, status 400 and code `validation.failed`. Use the structured fields for UI feedback.

## Diagnostic document format and identity

- When `DebugMode = true`, responses include `metadata.diagnostics` (`ExceptionDiagnosticDocument`, `schemaVersion: 1`) cataloging exceptions once by object identity (`exceptionId`, `type`, `message`, `stackTrace`, `innerExceptionIds`). Call-chain nodes reference the same IDs (see [tracing](../../monica-infra-observability/references/tracing.md)):

```json
{
  "diagnostics": {
    "schemaVersion": 1,
    "exceptionId": "e1",
    "exceptions": [
      {
        "id": "e1",
        "type": "System.InvalidOperationException",
        "message": "The operation failed.",
        "stackTrace": ["at Example.Service.Execute()"],
        "innerExceptionIds": ["e2"]
      },
      {
        "id": "e2",
        "type": "System.ArgumentException",
        "message": "The supplied value is invalid.",
        "stackTrace": ["at Example.Validator.Validate()"]
      }
    ]
  },
  "chain": { "exceptionId": "e1", "children": [] }
}
```

- **Local transaction aborts:** `TransactionRollbackOnlyException` identifies the rejected action and first failure cause (`InnerException` preserves caught-exception aborts; result-based aborts have no synthetic inner exception). See [first-failure diagnostics](../../monica-infra-persistence/references/transactions.md#first-failure-diagnostics).

## Post-commit failures

The default exception handler maps `TransactionPostCommitException` to `ResultStatus.InternalError` (500) with `metadata.error.code` equal to `ResultErrorCodes.TransactionPostCommitFailed` (`transaction.post_commit_failed`). This code and the trace identifier remain available with debug mode off. A transaction has committed. Avoid replaying the request and [reconcile its callbacks](../../monica-infra-persistence/references/transactions.md#work-after-a-successful-commit). A generic 500 or a lost response cannot establish rollback.

## Remote isolation and disabled-mode scrubbing

- Remote failures sit under a separate `remote` object with its own independent exception ID scope (a remote `e1` never refers to a local `e1`). Resolve each chain node’s `exceptionId` against that response’s `diagnostics.exceptions` catalog. A remote summary can arrive without any exception details. Capture limits bound text, stacks, and nesting (`truncated: true` when clipped).
- When `DebugMode = false`, response presentation strips `diagnostics`, `exception`, `detail`, `chain`, and `chain_error` metadata while preserving the public error/correlation contract and full host-side logging. Enabling `DebugMode` locally never forces downstream services to disclose details they did not return.
- Enabling diagnostics configures the host JSON encoder for readable UTF-8 and CLR punctuation (valid JSON; never embed raw response text into HTML/script without parsing).
