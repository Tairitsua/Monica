# ApplicationRequestHandler Template

The rules define the handler contract; snippets illustrate it. A DomainService is optional. The [connected example](17-connected-use-case-example.md) shows direct handler orchestration of a tracked entity transition and a materialized read.

## Variables

- `$FeatureName$`: use-case name, such as `GetOrder` or `ApproveOrder`
- `$RequestName$`: request type, such as `QueryGetOrder` or `CommandApproveOrder`
- `$RequestRoute$`: request-specific route segment, such as `tree`, `publish`, or `approve`
- `$ResponseName$`: response DTO type when the handler returns data
- `$RepositoryName$`: repository abstraction, such as `IRepositoryOrder`
- `$ApplicationNamespace$`: the application-layer namespace chosen by the architecture skill, such as `Roles.Ordering` or `Roles.Ordering.Reporting`

## Use When

- You need an application use case for a local UI, an internal consumer, or an explicitly published HTTP operation.
- The entry point should return `Result` or `Result<T>`.
- The use case orchestrates domain logic, repositories, and mapping, but does not own the business rules itself.

## Rules

- Use `ApplicationRequestHandler<TRequest, TResponse>`; `TResponse` always names the complete mediator response. Ordinary boundaries use `Result<TData>` or `Result`; an adopted custom response uses its exact type with the same base. The request implements the matching `IRequest<TResponse>` contract. There is no separate custom handler family or implicit result wrapping.
- Declare business collaborators in the constructor, preferably a primary constructor, and inject only dependencies the handler uses. Current-user access and ID generation are explicit application dependencies; do not add them to a shared service base or resolve them through `IServiceProvider` / `CachedServiceProvider`.
- Call every business Command or Query through its owning domain's generated API, including calls within one role. Inject `IOrderingCommandApi orders` and call `await orders.ApproveOrder(new CommandApproveOrder(orderId), cancellationToken)`. A local Shared transaction uses the same API. Publish an independently callable use case that lacks a generated method. Keep a private step on its owning method, entity, repository or domain service. The framework dispatcher activates handlers and applies execution policies.
- Reference `Monica.Generators` as an analyzer in each caller project. `AC1029` rejects injecting or resolving a request handler, including within a fresh scope. `AC1030` rejects application access to the mediator through injection, standard DI lookup, direct dispatch or a captured Send delegate. This includes unpublished requests and calls inside one domain. Generated HTTP receivers own inbound mediator dispatch.
- Use the inherited `Logger` in handler methods when logging is needed. Monica resolves it after activation from the
  host that owns the service instance; do not access it from a constructor.
- Make ordinary result requests implement `IQuery<TData>` or `ICommand<TData>`/`ICommand` according to their intent; `TData` is the payload inside the result envelope. Generated API method names always remove the request type's `Command` or `Query` prefix; choose the request name accordingly.
- Typed Query requests default to no root transaction independently of HTTP, publication and naming. Explicit concrete-handler ExecutionTransaction metadata may request a read-only consistency transaction. Ordinary queries and commands need no transaction attribute; orchestration commands may still select None. See the [transaction contract](../../monica-infra-persistence/references/transactions.md).
- The handler owns request execution and the public response. It may delegate the whole domain operation to a [DomainService](11-domain-service-template.md). A simple command can call the owning entity directly.
- Catch exceptions only for deliberate recovery, translation, or boundary-specific context. Do not smother useful failures.
- Inspect child results and decide explicitly whether a business failure requires rollback. Returned failures and exceptions handled before the owning boundary do not automatically roll back, including at the outermost handler; follow [business outcomes and explicit abort](../../monica-infra-persistence/references/transactions.md#business-outcomes-and-explicit-abort).
- Use `Monica.ApplicationModel.Abstractions` for commands and queries and `Monica.Application.Abstractions` for handlers; compose `AddApplication()` for shared execution without HTTP.
- Publish application-callable requests in Protocol with `[ApplicationOperation]` for internal calls or `[HttpEndpoint(method, route)]` for public REST, never both. Either supports Local execution. The host controls HTTP receiver publication.
- Do not put MVC `[Http*]`, `[Route]`, or `[From*]` attributes on the handler. The handler owns execution only.
- Publish requests in `*.PublishedLanguages.Domain{Domain}.Requests` or one of its descendants. Generate callers and receivers in the complete ApplicationHost from role metadata; Protocol itself chooses no transport.
- Keep role-local HTTP-only requests beside their handlers outside PublishedLanguages. Put wire settings in HttpApiContract and publish owned receivers from the host.
- A nightly job that selects flights with missing departure times can query its own flight repository directly. If that search is itself a business use case available to other callers, define the Query and call `IFlightQueryApi` from the first caller. The number of callers does not determine the boundary.
- Name a command handler `CommandHandler{Purpose}` and a query handler `QueryHandler{Purpose}`. Place its same-named file under `HandlersCommand/` or `HandlersQuery/` in the owning role.

## Generation and HTTP Mapping

Use [API generation and registration](../../monica-infra-execution/references/invocation.md) for the authoritative contract. Interfaces are stable across Debug/Release and HTTP publication. The complete ApplicationHost generates per-operation clients and owned HTTP receivers in Release too. Ordinary operations prefer Local, independently of active role ownership; only a real execution requirement warrants RunOnRole.

`[HttpEndpoint]` declares the public method, relative route and binding. `HttpApiContract` optionally sets their shared prefix. `[ApplicationOperation]` declares no public route; its remote transport uses a fixed JSON POST and requires explicit service admission. See `$monica-infra-execution` → `references/invocation.md#contract-and-generation-ownership`.

## Minimal Query Example

```csharp
using Monica.Core.Results;
using Monica.Core.Execution;
using Monica.ApplicationModel.Annotations;
using Monica.Repository.Persistence.Abstractions;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Abstractions;

namespace $ApplicationNamespace$.HandlersQuery;

[HttpEndpoint(
    ApiHttpMethod.Get,
    "$RequestRoute$",
    Binding = ApiRequestBinding.Query)]
[BuildingBlockMetadata(
    "$FeatureName$ Query",
    Description = "Requests the $FeatureName$ use case.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed record Query$FeatureName$(long Id) : IQuery<$ResponseName$>;

[BuildingBlockMetadata(
    "$FeatureName$",
    Description = "Coordinates the $FeatureName$ query boundary.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class QueryHandler$FeatureName$($RepositoryName$ repository)
    : ApplicationRequestHandler<Query$FeatureName$, Result<$ResponseName$>>
{
    public override async Task<Result<$ResponseName$>> Handle(
        Query$FeatureName$ request,
        CancellationToken cancellationToken)
    {
        var entity = await repository.FindAsync(request.Id, cancellationToken: cancellationToken);
        if (entity is null)
        {
            return Result.Failure<$ResponseName$>("$FeatureName$ target was not found.", ResultStatus.NotFound);
        }

        return Result.Success(new $ResponseName$
        {
            Id = entity.Id
        });
    }
}
```

## Minimal Command Example

```csharp
using Monica.Core.Results;
using Monica.ApplicationModel.Annotations;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Abstractions;

namespace $ApplicationNamespace$.HandlersCommand;

[HttpEndpoint(
    ApiHttpMethod.Post,
    "$RequestRoute$",
    Binding = ApiRequestBinding.Body)]
[BuildingBlockMetadata(
    "$FeatureName$ Command",
    Description = "Requests the $FeatureName$ use case.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed record Command$FeatureName$(long Id) : ICommand;

[BuildingBlockMetadata(
    "$FeatureName$",
    Description = "Coordinates the $FeatureName$ command boundary.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class CommandHandler$FeatureName$(IRepositoryOrder repository)
    : ApplicationRequestHandler<Command$FeatureName$, Result>
{
    public override async Task<Result> Handle(
        Command$FeatureName$ request,
        CancellationToken cancellationToken)
    {
        var order = await repository.GetAsync(request.Id, cancellationToken);
        order.Approve();
        return Result.Success();
    }
}
```

## Notes

- `Result.Success(value)` always carries data, including strings. Use `WithMessage` for a message and `Result.FromFailure<TData>` to forward an existing failure without losing metadata.
- If a query becomes complex because of filtering, paging, or policy checks, extract that logic before the handler turns procedural.
- API publication is namespace-driven, not handler-driven. Do not move a local request into `PublishedLanguages` merely to share a DTO.
