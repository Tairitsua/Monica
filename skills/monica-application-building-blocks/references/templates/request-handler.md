# Application request handlers

## When to use

Use `ApplicationRequestHandler<TRequest, TResponse>` to orchestrate a command or query and return its outcome. `TResponse` is the **complete** mediator response, including the result envelope. Map domain outcomes here. A simple transition can call the entity directly; a [domain service](domain-service.md) is useful when the business sequence spans objects.

## Placement and naming

In the owning role, put `CommandHandler{Purpose}.cs` in `HandlersCommand/` and `QueryHandler{Purpose}.cs` in `HandlersQuery/`. Match the [request](request.md) intent. Import `Monica.Application.Abstractions`, `Monica.ApplicationModel.Annotations` and `Monica.Core.Results`, plus the request, projection and repository namespaces.

## Minimal implementation

The command loads a tracked order. The query returns a materialized projection from the same narrow [repository](repository.md). Here `OrderSummary` is the published response shape; map a domain-private projection before returning it if the shapes differ.

```csharp
[BuildingBlockMetadata("Approve Order",
    Description = "Loads the order and coordinates its approval transition.", Tags = ["ordering", "approval"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class CommandHandlerApproveOrder(IRepositoryOrder repository)
    : ApplicationRequestHandler<CommandApproveOrder, Result>
{
    public override async Task<Result> Handle(CommandApproveOrder request, CancellationToken cancellationToken)
    {
        var order = await repository.GetAsync(request.Id, cancellationToken);
        order.Approve();
        return Result.Success();
    }
}
```

```csharp
[BuildingBlockMetadata("Get Order Summary",
    Description = "Returns a materialized order summary from its owning repository.", Tags = ["ordering", "approval"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class QueryHandlerGetOrder(IRepositoryOrder repository)
    : ApplicationRequestHandler<QueryGetOrder, Result<OrderSummary>>
{
    public override async Task<Result<OrderSummary>> Handle(QueryGetOrder request, CancellationToken cancellationToken)
    {
        var summary = await repository.FindSummaryAsync(request.Id, cancellationToken);
        return summary is null
            ? Result.Failure<OrderSummary>("Order was not found.", ResultStatus.NotFound)
            : Result.Success<OrderSummary>(summary);
    }
}
```

For a complete role-local HTTP variant, see the [connected example](../scenarios/connected-use-case.md). Resolve [metadata placeholders](../model/metadata-and-requirements.md) for each concrete type.

## Common mistakes

- Inject only the collaborators the handler uses. Access the inherited `Logger` in methods, not during construction. Leave dispatch to Monica; call other operations through their generated domain APIs.
- Do not implicitly hijack the caller's transaction ownership by opening an independent DI scope or manual UnitOfWork inside a reusable command handler; that breaks `ApiTransaction.Shared` composition and hides outer retry boundaries ([commit and ownership](../scenarios/composition-by-semantics.md#what-must-commit-together)).
- Do not wrap a response twice or turn a failure into successful data. Inspect child results: returning a failure does not itself request rollback.
- Do not save a repository independently or assume a query opens a write transaction. For slow external work, choose the [commit boundary](../scenarios/composition-by-semantics.md#what-must-commit-together) before coding.

## Related infrastructure

| Need | Read |
| --- | --- |
| Construct and forward results | `$monica-infra-execution` → `references/results.md` |
| Commit, query defaults and explicit abort | `$monica-infra-persistence` → `references/transactions.md` |
| Call another operation | `$monica-infra-execution` → `references/invocation.md` |
