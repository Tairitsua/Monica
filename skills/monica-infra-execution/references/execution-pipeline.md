# Register and diagnose execution behaviors

The plan workbench and scoped `ExecutionPipelineCatalogFacade` require `ExecutionPipeline.View`. Authorization composes the pipeline and registers the operator facade. For a pipeline-only host, add `monica.AddAuthorization(a => a.For(ExecutionPipelinePermissions.View).RequireAuthenticated())` and configure the caller identity before requesting diagnostics.

Inside `builder.AddMonica(...)`, use `monica.AddExecutionPipeline()` for a host that needs typed execution. Register each behavior once with the desired order and descriptor filter. To select EventBus operations, filter by `EventBusExecutionPoints.Handler` or `EventBusExecutionPoints.BatchHandler`. In this example, the application supplies `AuditBehavior`, a closed implementation of `IExecutionBehavior<TInput, TResult>` for its input and result types.

```csharp
monica.AddExecutionPipeline()
    .AddBehavior<AuditBehavior>(descriptorFilter: descriptor => descriptor.IsBusinessOperation);
```

The default order is `ExecutionBehaviorOrder.Application` and the default lifetime is transient. The host rejects duplicate behavior types and conflicting registrations for the same behavior service. Business filters can apply to HTTP and non-HTTP execution points.

Generated operations exclude the trailing cancellation token from `TInput`. Zero arguments use `ValueTuple`, one uses its declared type, and several use a C# tuple in declaration order. For `ReadAsync(Guid id, Filter query, CancellationToken ct)` returning `Task<Result<Row>>`, register a closed `IExecutionBehavior<(Guid Id, Filter Query), Result<Row>>` and filter by `OperationKey` when other operations share the signature. The `OperationInput` feature supplies the business object for validation. A stream leaves the pipeline at iterator creation and cannot use automatic transactions.

For behavior specific to a public endpoint, check the operation key and the binding of this invocation. A local call has no transport feature, even when its caller has an active HTTP request. Internal RPC supplies the operation's `InternalRpcBinding`. Use the binding's `ParameterSources` to identify a JSON body before reading `OperationInput`.

```csharp
if (context.Descriptor.OperationKey == operationId &&
    context.Features.TryGet<OperationHttpBinding>(out var binding) &&
    binding == model.GetOperation(operationId).PublicHttpBinding)
{
    // Apply the public endpoint policy for this operation.
}
```

## Diagnose a missing behavior

1. Confirm the operation reaches its execution point. For a missing HTTP route, start with [endpoint admission](../../monica-infra-web/references/endpoints-and-execution.md#role-owned-endpoint-admission).
2. Run the operation or explicitly inspect its plan. `ExecutionPipelineCatalogFacade.GetSnapshotAsync()` reads cached metadata. Registration alone does not populate the observed plans.
3. Find the descriptor and compare its effective behavior order and excluded registrations. A ready plan can short-circuit before the handler. A faulted plan rethrows its cached construction exception until host restart. Fix the reported construction failure before retrying.
4. Use the full `OperationKey` to identify an aggregate. `ExecutionOperationKey.ReadIdentity(key)` extracts the point and component and preserves embedded separators. A direct timing scope or incomplete key returns null.

## Inspect the host snapshot

In a Web host, `AddExecutionPipelineUI()` (package `Monica.Core.UI`) composes the pipeline, localization and Console modules. Grant `ExecutionPipeline.View` to diagnostics readers. With `AddUIShell()`, find the page under Diagnostics. For an optional link from another package, check `IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.ExecutionPipeline, ct)` on `IPageAccess`. Open `/execution/pipeline` to compare observed plans by execution point. The plan drawer lists the behavior chain from outermost to innermost. The behavior drawer shows its reach and registration provenance. Refresh takes a new snapshot. A failed refresh retains the last successful capture marked stale.

An outlined UnitOfWork station indicates `Inherit`. The operation joins an existing unit of work and starts none of its own. A missing pipeline authorization behavior says nothing about ASP.NET Core middleware or fallback policy. Construction time measures plan materialization. A build still running after one second at capture appears stalled. For transaction defaults and overrides, see [execution transactions](../../monica-infra-persistence/references/transactions.md).
