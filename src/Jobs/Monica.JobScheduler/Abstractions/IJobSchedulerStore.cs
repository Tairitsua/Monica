using Monica.Locker.Leases;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.Abstractions;

/// <summary>
/// Provides the single durable correctness boundary for definition and execution state.
/// </summary>
public interface IJobSchedulerStore : IJobDefinitionStore, IJobExecutionStore, IJobSchedulerAnalyticsStore
{
    /// <summary>Queries bounded cleanup candidates with complete counts. Stale observations only identify owners requiring confirmation.</summary>
    Task<JobDefinitionCleanupSnapshot> QueryDefinitionCleanupAsync(string schedulerScopeKey,
        JobDefinitionCleanupQuery query, CancellationToken cancellationToken = default);

    /// <summary>Reviews at most 100 exact definitions, including protected and missing targets. Counts are authoritative, not sampled.</summary>
    Task<JobDefinitionCleanupPlan> PreviewDefinitionCleanupAsync(string schedulerScopeKey,
        IReadOnlyList<JobId> ids, bool cancelQueued, CancellationToken cancellationToken = default);

    /// <summary>Atomically revalidates and removes an exact reviewed set, its policies, cursors and idle gates. Preserves executions and owner fences.</summary>
    /// <remarks>Any changed target rejects the entire request. Running claims, even expired ones, must finish or be recovered first. Cancellation is bounded to 1,000 queued instances.</remarks>
    Task<JobDefinitionMaintenanceResult> RemoveDefinitionsAsync(string schedulerScopeKey,
        JobDefinitionCleanupRequest request, CancellationToken cancellationToken = default);

    /// <summary>Observes the exact publication and active-work prerequisites for explicit owner retirement.</summary>
    Task<JobOwnerRetirementPreview> PreviewOwnerRetirementAsync(string schedulerScopeKey, string ownerKey,
        CancellationToken cancellationToken = default);

    /// <summary>After publisher shutdown, revalidates the preview and durably rejects all subsequent owner publication. Retains queued instances and history.</summary>
    /// <remarks>Retirement is explicit, never inferred from age. A retired identity has no automatic reactivation path.</remarks>
    Task<JobDefinitionMaintenanceResult> RetireOwnerAsync(string schedulerScopeKey, string ownerKey,
        string expectedStamp, CancellationToken cancellationToken = default);

    /// <summary>Gets role leases bound to this store's correctness authority, distinct from job execution claims.</summary>
    IExclusiveLeaseStore CoordinatorLeases { get; }

    /// <summary>Observes retained coordinator holders and expiries in one exact scope without exposing tokens.</summary>
    /// <remarks>This read does not acquire or renew any lease. Expired records remain visible for diagnosis.</remarks>
    Task<JobCoordinatorSnapshot> GetCoordinatorSnapshotAsync(string schedulerScopeKey,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes terminal executions under each job's stored count and age limits in a bounded pass.</summary>
    /// <remarks>Jobs without a definition use the orphan limit. Resume after the last fully scanned job,
    /// revisiting a partially cleared job before advancing. Queued and running executions are preserved.</remarks>
    Task<JobHistoryCleanupResult> CleanupHistoryAsync(JobHistoryCleanupRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the operational projection for one exact job definition.
    /// </summary>
    /// <returns>
    /// The bounded operational projection, or <see langword="null"/> when the identity is unknown.
    /// </returns>
    Task<JobOperationalSummary?> GetOperationalSummaryAsync(
        string schedulerScopeKey,
        JobId jobId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Queries a page of definitions enriched with their recurring cursor, newest execution, and active queue counts.
    /// </summary>
    /// <remarks>
    /// Definition filters and ordering are applied before runtime enrichment, keeping execution and cursor reads
    /// bounded to the selected definition page. Returned execution snapshots omit retained audit history.
    /// </remarks>
    Task<QueryResult<JobOperationalSummary>> QueryOperationalSummariesAsync(
        string schedulerScopeKey,
        JobDefinitionQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Aggregates every owner's definition counts by presence, active queue depth, and snapshot freshness in one
    /// scope. The result is ordered by owner key.
    /// </summary>
    Task<IReadOnlyList<JobOwnerSummary>> QueryOwnerSummariesAsync(
        string schedulerScopeKey,
        CancellationToken cancellationToken = default);
}
