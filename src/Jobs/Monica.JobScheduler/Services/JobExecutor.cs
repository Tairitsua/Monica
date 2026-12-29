using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Execution;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Models;

namespace Monica.JobScheduler.Services;

/// <summary>
/// Executes one scheduler-owned job attempt through the shared execution pipeline.
/// The durable store and worker remain responsible for state, timeout, concurrency, retry, and fencing.
/// </summary>
internal sealed class JobExecutor
{
    private static readonly ConcurrentDictionary<Type, Func<JobExecutor, object, JobExecutionContext, Task>>
        TRIGGERED_EXECUTORS = new();

    /// <summary>Runs a recurring job in the caller's dedicated attempt scope.</summary>
    public Task ExecuteRecurringJobAsync(JobExecutionContext context) => ExecuteAsync(context, JobType.Recurring);

    /// <summary>Runs a typed or parameterless trigger in the caller's dedicated attempt scope.</summary>
    public Task ExecuteTriggeredJobAsync(JobExecutionContext context) => ExecuteAsync(context, JobType.Triggered);

    private async Task ExecuteAsync(JobExecutionContext context, JobType type)
    {
        var scope = context.ServiceProvider.GetService<JobExecutionScope>();
        if (scope is not null) scope.Current = context;
        try
        {
            var job = ResolveJob(context);
            if (context.JobArgs is null)
                await ExecuteParameterlessAsync(job, context, type);
            else
                await TRIGGERED_EXECUTORS.GetOrAdd(context.JobType, CreateTriggeredExecutor)(this, job, context);
        }
        finally
        {
            if (scope is not null) scope.Current = null;
        }
    }

    private async Task ExecuteParameterlessAsync(object job, JobExecutionContext context, JobType type)
    {
        if (job is not IJob recurringJob)
        {
            throw new InvalidOperationException(
                $"Job type does not implement {nameof(IJob)}: {context.JobType.FullName}");
        }

        var descriptor = ExecutionDescriptor.ForInterface<ExecutionUnit, ExecutionUnit>(
            type == JobType.Recurring ? JobSchedulerExecutionPoints.RecurringAttempt : JobSchedulerExecutionPoints.TriggeredAttempt,
            context.JobType,
            typeof(IJob),
            isBusinessOperation: true,
            transactionMode: ExecutionTransactionMode.Inherit);
        await ExecuteAttemptAsync(
            job,
            context,
            descriptor,
            ExecutionUnit.Value,
            type,
            () => recurringJob.ExecuteAsync(context.CancellationToken)).ConfigureAwait(false);
    }

    private async Task ExecuteTriggeredJobAsync<TArgs>(
        object job,
        JobExecutionContext context)
        where TArgs : class
    {
        if (job is not IJob<TArgs> triggeredJob)
        {
            throw new InvalidOperationException(
                $"Job type does not implement IJob<{typeof(TArgs).FullName}>: {context.JobType.FullName}");
        }

        if (context.JobArgs is not TArgs arguments)
        {
            throw new InvalidOperationException(
                $"Triggered job '{context.JobType.FullName}' requires arguments of type '{typeof(TArgs).FullName}'.");
        }

        var descriptor = ExecutionDescriptor.ForInterface<TArgs, ExecutionUnit>(
            JobSchedulerExecutionPoints.TriggeredAttempt,
            context.JobType,
            typeof(IJob<TArgs>),
            isBusinessOperation: true,
            transactionMode: ExecutionTransactionMode.Inherit);
        await ExecuteAttemptAsync(
            job,
            context,
            descriptor,
            arguments,
            JobType.Triggered,
            () => triggeredJob.ExecuteAsync(arguments, context.CancellationToken)).ConfigureAwait(false);
    }

    private static object ResolveJob(JobExecutionContext context)
    {
        return context.ServiceProvider.GetService(context.JobType)
               ?? throw new InvalidOperationException(
                   $"The job type is not registered in DI: {context.JobType.FullName}");
    }

    private static Func<JobExecutor, object, JobExecutionContext, Task> CreateTriggeredExecutor(Type jobType)
    {
        var contract = jobType.GetInterfaces().SingleOrDefault(
            static candidate => candidate.IsGenericType
                                && candidate.GetGenericTypeDefinition() == typeof(IJob<>))
            ?? throw new InvalidOperationException(
                $"Job type does not implement {typeof(IJob<>).Name}: {jobType.FullName}");
        var argumentsType = contract.GetGenericArguments()[0];

        var executorParameter = Expression.Parameter(typeof(JobExecutor), "executor");
        var jobParameter = Expression.Parameter(typeof(object), "job");
        var contextParameter = Expression.Parameter(typeof(JobExecutionContext), "context");
        var method = typeof(JobExecutor)
            .GetMethod(
                nameof(ExecuteTriggeredJobAsync),
                BindingFlags.Instance | BindingFlags.NonPublic,
                [typeof(object), typeof(JobExecutionContext)])!
            .MakeGenericMethod(argumentsType);
        var call = Expression.Call(executorParameter, method, jobParameter, contextParameter);

        return Expression.Lambda<Func<JobExecutor, object, JobExecutionContext, Task>>(
            call,
            executorParameter,
            jobParameter,
            contextParameter).Compile();
    }

    private async Task ExecuteAttemptAsync<TInput>(
        object job,
        JobExecutionContext jobContext,
        ExecutionDescriptor descriptor,
        TInput input,
        JobType jobType,
        Func<Task> executeJob)
    {
        var features = new ExecutionFeatureCollection();
        features.Set(new JobExecutionFeature(jobContext.InstanceId, jobType));
        await jobContext.ServiceProvider.GetRequiredService<IExecutionPipeline>()
            .ExecuteAsync(descriptor, input, job, executeJob, jobContext.CancellationToken, features)
            .ConfigureAwait(false);
    }
}
