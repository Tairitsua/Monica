# Exception response diagnostics

`AddExceptionHandling()` requires a Web host and converts unhandled exceptions into Monica result envelopes. Technical detail disclosure is governed by the shared [application debug policy](../../monica-infra-hosting/references/debug-mode.md) (defaults to `false` in all environments):

```csharp
monica.AddExceptionHandling();
monica.ConfigureApplication(options => options.DebugMode = true);
```

## Validation rejections

`AddApplication()` validates inputs before handler execution. A `RequestValidationException` carries the original `ValidationErrors`. For HTTP callers the mapper flattens nested results into `metadata.error.fields` with JSON member paths such as `items[1].name`, status 400 and code `validation.failed`. Use the structured fields for UI feedback.

## Diagnostic document format and identity

- `BusinessException` maps to `Result.Failure(business.Message)` on HTTP endpoints; it does **not** alter the EventBus processing retry budget. See `$monica-infra-messaging` → `references/event-bus.md#processing-retries-and-dead-letters`.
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

## Remote isolation and disabled-mode scrubbing

- Remote failures sit under a separate `remote` object with its own independent exception ID scope (a remote `e1` never refers to a local `e1`). Capture limits bound text, stacks, and nesting (`truncated: true` when clipped).
- When `DebugMode = false`, response presentation strips `diagnostics`, `exception`, `detail`, `chain`, and `chain_error` metadata while preserving the public error/correlation contract and full host-side logging. Enabling `DebugMode` locally never forces downstream services to disclose details they did not return.
- Enabling diagnostics configures the host JSON encoder for readable UTF-8 and CLR punctuation (valid JSON; never embed raw response text into HTML/script without parsing).
