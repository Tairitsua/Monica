using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Services;

namespace Monica.Testing.Hosting;

/// <summary>Executes a job through the scenario host's execution pipeline.</summary>
public static class JobTestScopeExtensions
{
    /// <summary>Runs one recurring attempt in the supplied scope with its cancellation token.</summary>
    /// <typeparam name="TJob">The concrete job registered in the host.</typeparam>
    /// <param name="scope">A dedicated test scope with the production execution pipeline.</param>
    /// <param name="instanceId">Synthetic identity for this attempt.</param>
    /// <remarks>
    /// The caller owns the scope. Await the attempt before disposing it or starting another attempt.
    /// A host with JobScheduler also supplies <see cref="IJobExecutionContext"/> during the call.
    /// This operation never claims a lease, persists history, retries or starts a scheduler worker.
    /// </remarks>
    public static Task ExecuteRecurringJobAsync<TJob>(this MonicaTestScope scope, string instanceId)
        where TJob : class, IJob
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return new JobExecutor().ExecuteRecurringJobAsync(new JobExecutionContext
        {
            InstanceId = instanceId,
            ServiceProvider = scope.ServiceProvider,
            JobType = typeof(TJob),
            CancellationToken = scope.CancellationToken
        });
    }
}
