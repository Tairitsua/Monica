# Scheduled and triggered jobs

## When to use

Give work a job when it needs its own scheduled or triggered execution, history or operator control. Use `IJob` with a cron expression for periodic work. Use `IJob` without a schedule for a parameterless trigger, or `IJob<TArgs>` for a typed trigger. A retry requirement alone does not imply a job; first identify [who owns execution](../scenarios/composition-by-semantics.md#who-owns-execution).

For one job in an existing ASP.NET Core executable, use `$monica-infra-jobs` → `references/scheduler.md#add-one-job-to-an-existing-web-host`. The role and metadata conventions below apply to application building blocks.

## Placement and naming

Put `Worker{Purpose}` or `Job{Purpose}` in the owning role's `Jobs/` folder. `$ApplicationNamespace$` is the role namespace. Keep argument types small and serializable, with no scoped services or tracked entities. Resolve [metadata placeholders](../model/metadata-and-requirements.md) on the concrete jobs.

## Minimal implementation

Register the scheduler once in the host. Job discovery supplies a fresh scope per attempt. Inject `IJobExecutionContext` for the durable instance ID and `RecordExecutionLogAsync`. Use `ILogger<TJob>` for application logs. Enqueue through `IJobManager.EnqueueAsync<TJob>()` or `EnqueueAsync<TJob, TArgs>(args)`. A stable instance ID deduplicates immediate submissions while the execution is retained.

```csharp
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Annotations;
using Monica.ApplicationModel.Annotations;

namespace $ApplicationNamespace$.Jobs;

[JobConfig(CronSchedule = "0 */5 * * * *", RetryCount = 3)]
[BuildingBlockMetadata(
    "Refresh Order Snapshot Worker",
    Description = "Refreshes order snapshots on a fixed schedule.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class WorkerRefreshOrderSnapshot(DomainServiceRefreshOrderSnapshot domainService)
    : IJob
{
    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        await domainService.ExecuteAsync(cancellationToken);
    }
}
```

### Triggered job

```csharp
using Monica.JobScheduler.Abstractions;
using Monica.ApplicationModel.Annotations;

namespace $ApplicationNamespace$.Jobs;

public sealed class RefreshOrderSnapshotArgs
{
    public long OrderId { get; init; }
}

[BuildingBlockMetadata(
    "Refresh Order Snapshot Job",
    Description = "Refreshes one order snapshot asynchronously.",
    Tags = ["$SubdomainTag$", "$FeatureTag$"])]
[BuildingBlockRequirement("$RequirementId$")]
public sealed class JobRefreshOrderSnapshot(DomainServiceRefreshOrderSnapshot domainService)
    : IJob<RefreshOrderSnapshotArgs>
{
    public async Task ExecuteAsync(
        RefreshOrderSnapshotArgs parameters,
        CancellationToken cancellationToken)
    {
        await domainService.ExecuteAsync(parameters.OrderId, cancellationToken);
    }
}
```

## Common mistakes

- Do not replay an entire approval to retry a failed notification. Keep delivery policy with the [event consumer](event-handler.md) and define what a repeated job may safely do.
- Do not add a debug runner or start a permanent loop. Use the [local execution profile](../../../monica-application/references/04-startup-and-local-execution.md) for Manual activation and a [hosted service](hosted-service.md) for continuous ownership.

## Related infrastructure

| Need | Read |
| --- | --- |
| Scheduled execution, registration and durable stores | `$monica-infra-jobs` → `references/scheduler.md` |
| Trigger, cancel or inspect a run | `$monica-infra-jobs` → `references/scheduler-operations.md` |
