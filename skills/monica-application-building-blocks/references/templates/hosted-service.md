# Hosted services and scoped work

## When to use

Choose `MoHostedService` for owned resource start/stop and `MoBackgroundService` for a continuous asynchronous loop. Both are `HostedService` building blocks. Use a [seeder](../model/adapters-and-support-types.md#startup-seeder) for finite preparation or a [job](job.md) for independent runs. Do not introduce a second worker for a processor already owned by DataChannel.

Select the intake mechanism by durability need before copying the in-memory buffer example below:

| Business need | Preferred shape |
| --- | --- |
| No asynchronous handoff needed | Call directly in the same transaction ([composition semantics](../scenarios/composition-by-semantics.md)) |
| Restart loss is acceptable or state is rebuildable | Bounded in-memory buffer (`Channel<T>`) with `MoBackgroundService` (example below) |
| Accepted work must eventually be processed across restarts | Persist durable `Pending` work in the owning business table; use one bounded-concurrency `MoBackgroundService` that scans on startup/idle, accepts a non-authoritative wakeup signal, and claims rows inside the processing transaction via database row lock or conditional update |

When using durable pending rows, keep four constraints clear: a wakeup signal is an optimization, never the reliability source; committing a `Processing` claim ahead of work reintroduces lease expiry and orphan recovery; one service class still runs on every active replica and needs database-level concurrency protection; and locking one pending row does not by itself enforce strict cross-record arrival order.

## Placement and naming

Put `HostedService{Purpose}.cs` or `BackgroundService{Purpose}.cs` under the owning role's `HostedServices/`. Declare the concrete service first, then its exclusive input, buffer and work item. Only the service is a discovered kind here. Keep registrations in the role's existing `ApplicationRegistration`.

## Minimal implementation

Pass `ILogger<TWorker>` to `MoHostedService` or `MoBackgroundService` for lifecycle diagnostics. Use the inherited read-only `Logger` for additional worker logs. Keep scoped dependencies, including `ICachedServiceProvider`, out of the singleton.

This serial consumer uses the [connected example's](../scenarios/connected-use-case.md) `Order` and `IRepositoryOrder`. Its singleton buffer admits at most 128 waiting items and rejects before startup, when full or after closure. Admission acknowledges memory storage, not approval. Restart loss is acceptable here. Each accepted item gets a finite scope; missing or approved orders are skipped. Unexpected failure closes admission and faults the service.

```csharp
using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Execution;
using Monica.Core.HostedService.Abstractions;
using Monica.Core.HostedService.Models;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.Modules;
using Monica.ApplicationModel.Annotations;
using Domains.Ordering.Repositories;

namespace Roles.Ordering.HostedServices;

[BuildingBlockMetadata("Order approval consumer",
    Description = "Serially processes admitted approvals in finite operation scopes.",
    Tags = ["ordering", "approval"])]
public sealed class BackgroundServiceOrderApproval(
    OrderApprovalBuffer buffer,
    IObservableInstanceRegistry observableRegistry,
    IOptions<ModuleHostedServiceOption> options,
    IServiceScopeFactory serviceScopeFactory,
    ILogger<BackgroundServiceOrderApproval> logger)
    : MoBackgroundService(observableRegistry, options, serviceScopeFactory, logger)
{
    protected override Task OnStartedAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        buffer.StartAccepting();
        return Task.CompletedTask;
    }

    protected override async Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var input in buffer.Reader.ReadAllAsync(stoppingToken))
            {
                stoppingToken.ThrowIfCancellationRequested();
                var changed = await ExecuteWorkItemAsync<
                    OrderApprovalWorkItem, OrderApprovalInput, bool>(input, stoppingToken);
                RecordState(changed ? "Order approved" : "Order missing or already approved",
                    HostedServiceState.Executing);
            }
        }
        finally
        {
            buffer.Complete();
            buffer.DiscardPending();
        }
    }

    protected override async Task OnStoppingAsync(CancellationToken cancellationToken)
    {
        buffer.Complete();
        if (ExecuteTask is not { } execution) return;

        try
        {
            await execution.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RecordState("Drain deadline elapsed; cancel remaining work",
                HostedServiceState.Stopping, logLevel: LogLevel.Warning);
        }
    }
}

public sealed record OrderApprovalInput(long OrderId);

public sealed class OrderApprovalBuffer
{
    private int _admission; // 0: not started, 1: accepting, 2: permanently closed.
    private readonly Channel<OrderApprovalInput> _channel =
        Channel.CreateBounded<OrderApprovalInput>(new BoundedChannelOptions(128)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });

    public bool TryEnqueue(OrderApprovalInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.OrderId > 0 && Volatile.Read(ref _admission) == 1
            && _channel.Writer.TryWrite(input);
    }

    internal ChannelReader<OrderApprovalInput> Reader => _channel.Reader;
    internal void StartAccepting() => Interlocked.CompareExchange(ref _admission, 1, 0);

    internal void Complete()
    {
        Interlocked.Exchange(ref _admission, 2);
        _channel.Writer.TryComplete();
    }

    internal void DiscardPending()
    {
        while (_channel.Reader.TryRead(out _)) { }
    }
}

public sealed class OrderApprovalWorkItem(IRepositoryOrder repository)
    : IHostedServiceWorkItem<OrderApprovalInput, bool>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic)]
    public async Task<bool> ExecuteAsync(
        OrderApprovalInput input, CancellationToken cancellationToken)
    {
        var order = await repository.FindAsync(
            input.OrderId, cancellationToken: cancellationToken);
        if (order is null || order.IsApproved) return false;

        order.Approve();
        return true;
    }
}
```

Producers inject only `OrderApprovalBuffer` and handle `false` from `TryEnqueue`. `TryWrite` with `BoundedChannelFullMode.Wait` rejects a full buffer without evicting accepted items. On shutdown the service closes admission and waits for the loop until the deadline; cancellation then ends cooperative work and pending items are discarded.

Keep the buffer available to reject input when the consumer is held. Add these contributions to the owning role registration, using the host's existing application model and scoped repository composition:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Abstractions;
using Monica.Modules;

namespace Roles.Ordering.HostedServices;

public sealed class RoleRegistration : ApplicationRegistration
{
    public override void ConfigurePassive(ApplicationRegistrationContext context)
    {
        context.Services.AddSingleton<OrderApprovalBuffer>();
        context.Services.AddScoped<OrderApprovalWorkItem>();
    }

    public override void ConfigureActive(ApplicationRegistrationContext context)
    {
        context.Monica.AddHostedService();
        context.Services.AddHostedService<BackgroundServiceOrderApproval>();
    }
}
```

## Common mistakes

- Register one host-owned service. Do not start work in its constructor, add another singleton instance, or use `[ProcessLocal]` to bypass role activation. A held consumer must not accept work.
- Never retain scoped repositories, API clients or current-user state in the loop. Call `ExecuteWorkItemAsync` for each bounded operation. Keep queue waits outside transactions and transaction overrides on the concrete work item's `ExecuteAsync`.
- Specify ordering, capacity, acknowledgment and restart policy. Serial processing here is per process, not cluster exclusion. Use durable delivery if loss is unacceptable.
- Await child tasks and pass cancellation through waits and dependencies. A deadline cannot force an uncooperative dependency to stop or resolve an ambiguous commit.

## Related infrastructure

| Need | Read |
| --- | --- |
| Registration, lifecycle and scoped work | `$monica-infra-hosting` → `references/hosted-services.md` |
| Transaction ownership | `$monica-infra-persistence` → `references/transactions.md` |
| Durable handoff | `$monica-infra-persistence` → `references/transactional-events.md` |
