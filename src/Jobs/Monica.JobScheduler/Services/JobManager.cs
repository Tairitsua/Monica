using System.Text.Json;
using Microsoft.Extensions.Options;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Services.Support;
using Monica.Modules;

namespace Monica.JobScheduler.Services;

internal sealed class JobManager(
    IReadOnlyList<LocalJobDefinition> localDefinitions,
    IJobSchedulerStore store,
    IOptions<ModuleJobSchedulerOption> options,
    TimeProvider timeProvider,
    JobSchedulerRuntimeState runtime) : IJobManager
{
    private readonly IReadOnlyDictionary<Type, LocalJobDefinition> _jobs =
        localDefinitions.ToDictionary(definition => definition.JobClrType);

    public Task<string> EnqueueAsync<TJob>(TimeSpan? delay = null, CancellationToken cancellationToken = default,
        string? instanceId = null) where TJob : IJob =>
        EnqueueAsync(typeof(TJob), null, delay, cancellationToken, instanceId);

    public Task<string> EnqueueAsync<TJob, TArgs>(TArgs args, TimeSpan? delay = null,
        CancellationToken cancellationToken = default, string? instanceId = null)
        where TJob : IJob<TArgs> where TArgs : class
    {
        ArgumentNullException.ThrowIfNull(args);
        return EnqueueAsync(typeof(TJob), JsonSerializer.Serialize(args, options.Value.JobArgsSerializerOptions),
            delay, cancellationToken, instanceId);
    }

    private async Task<string> EnqueueAsync(Type jobType, string? payload, TimeSpan? delay,
        CancellationToken cancellationToken, string? instanceId)
    {
        if (delay < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(delay));
        if (delay > TimeSpan.Zero && instanceId is not null)
            throw new ArgumentException("Use an absolute AvailableAtUtc on the store for idempotent delayed enqueue.", nameof(delay));
        if (!_jobs.TryGetValue(jobType, out var localDefinition) || localDefinition.Declaration.JobType != JobType.Triggered)
            throw new InvalidOperationException($"No local triggered job is registered for '{jobType.FullName}'.");

        var schedulerOptions = options.Value;
        instanceId ??= Guid.CreateVersion7().ToString("D");
        await store.EnqueueAsync(new JobEnqueueRequest
        {
            InstanceId = instanceId,
            SchedulerScopeKey = schedulerOptions.SchedulerScopeKey,
            OwnerKey = localDefinition.OwnerKey,
            JobKey = localDefinition.Declaration.JobKey,
            ExpectedJobArgsKey = localDefinition.Declaration.JobArgsKey,
            JobArgs = payload,
            AvailableAtUtc = delay > TimeSpan.Zero ? timeProvider.GetUtcNow().Add(delay.Value) : null,
            EnqueueReason = delay is null
                ? "Triggered execution enqueued"
                : $"Triggered execution delayed by {delay.Value}"
        }, cancellationToken);
        runtime.WakeWorker();
        return instanceId;
    }

    /// <inheritdoc />
    public Task<JobCancellationResult> CancelExecutionAsync(
        string instanceId,
        CancellationToken cancellationToken = default)
    {
        return store.RequestCancellationAsync(
            options.Value.SchedulerScopeKey,
            instanceId,
            "Cancellation requested by application",
            cancellationToken);
    }
}
