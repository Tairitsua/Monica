using System.Security.Cryptography;
using System.Text.Json;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Modules;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.Models.Definitions;

/// <summary>
/// Projects one persisted job definition: the immutable code declaration published by its owner, the independent
/// operator policy, and the owner's latest observation state.
/// </summary>
public sealed record JobDefinition
{
    /// <summary>Occurrences skipped at capacity since this definition was created. No execution is enqueued.</summary>
    public long SkippedCount { get; init; }

    /// <summary>Store time when capacity last prevented admission.</summary>
    public DateTimeOffset? LastSkippedAtUtc { get; init; }

    public required string SchedulerScopeKey { get; init; }

    /// <summary>
    /// Gets the stable identity of the application or deployment unit that owns and executes the job.
    /// </summary>
    public required string OwnerKey { get; init; }

    public required JobDeclaration Declaration { get; init; }
    public required JobPolicy Policy { get; init; }

    /// <summary>
    /// Gets whether the definition was present in the owner's latest published snapshot. Absent definitions remain
    /// queryable for audit and policy retention, but reject new admission.
    /// </summary>
    public bool IsPresent { get; init; }

    /// <summary>Gets when the definition last became absent. Null means present or legacy transition metadata is unavailable.</summary>
    public DateTimeOffset? AbsentSinceUtc { get; init; }

    /// <summary>
    /// Gets the latest accepted startup publication check in UTC. It provides no worker liveness guarantee.
    /// </summary>
    public DateTimeOffset LastObservedAtUtc { get; init; }

    /// <summary>
    /// Gets the identity of this definition.
    /// </summary>
    public JobId Id => new(OwnerKey, Declaration.JobKey);

    /// <summary>
    /// Gets the operator-visible configuration produced from the immutable declaration and sticky policy overrides.
    /// </summary>
    public EffectiveJobConfiguration EffectiveConfiguration => Policy.Overrides.Resolve(Declaration);

    /// <summary>
    /// Gets whether the effective operator policy prevents new automatic or triggered admission.
    /// </summary>
    public bool IsDisabled => EffectiveConfiguration.IsDisabled;

    /// <summary>
    /// Captures the exact effective configuration as a durable execution template. Later declaration, policy, or
    /// schedule edits do not change work that has already entered the queue.
    /// </summary>
    public JobExecutionTemplate CreateExecutionTemplate() => CreateExecutionTemplate(EffectiveConfiguration);

    internal JobExecutionTemplate CreateExecutionTemplate(EffectiveJobConfiguration effective)
    {
        return new JobExecutionTemplate
        {
            SchedulerScopeKey = SchedulerScopeKey,
            OwnerKey = OwnerKey,
            JobKey = Declaration.JobKey,
            JobName = effective.JobName,
            JobType = Declaration.JobType,
            JobArgsKey = Declaration.JobArgsKey,
            MaxConcurrency = effective.MaxConcurrency,
            RetryCount = effective.RetryCount,
            MaxExecutionTimeout = effective.MaxExecutionTimeout
        };
    }
}

/// <summary>
/// Publishes the complete declaration set discovered by one owner host.
/// </summary>
/// <remarks>
/// An identical publication refreshes its observation time and may advance its deployment revision.
/// Declarations missing from the latest snapshot mark their persisted definitions absent without deleting operator
/// policy, so a job that returns later resumes with its sticky overrides intact.
/// </remarks>
public sealed record JobOwnerSnapshot
{
    /// <summary>Freezes and validates the full owner declaration set, including an intentionally empty set.</summary>
    public JobOwnerSnapshot(string schedulerScopeKey, string ownerKey, IReadOnlyList<JobDeclaration> declarations)
        : this(schedulerScopeKey, ownerKey, declarations.Select(static job => job.NormalizeAndValidate()).ToArray())
    {
    }

    private JobOwnerSnapshot(string schedulerScopeKey, string ownerKey, JobDeclaration[] jobs)
    {
        JobSchedulerIdentity.ValidateStandard(schedulerScopeKey, nameof(schedulerScopeKey));
        JobSchedulerIdentity.ValidateStandard(ownerKey, nameof(ownerKey));
        SchedulerScopeKey = schedulerScopeKey;
        OwnerKey = ownerKey;
        Array.Sort(jobs, static (a, b) => string.CompareOrdinal(a.JobKey, b.JobKey));
        for (var i = 1; i < jobs.Length; i++)
            if (jobs[i - 1].JobKey == jobs[i].JobKey)
                throw new ArgumentException($"Duplicate job '{jobs[i].JobKey}' in owner '{ownerKey}'.", nameof(jobs));

        Declarations = Array.AsReadOnly(jobs);
        HasRecurringJobs = jobs.Any(static job => job.JobType == JobType.Recurring);
        ManifestHash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(jobs, JsonSerializerOptions.Web)));
    }

    /// <summary>Gets the shared scheduler scope.</summary>
    public string SchedulerScopeKey { get; }

    /// <summary>Gets the logical owner publishing these declarations.</summary>
    public string OwnerKey { get; }

    /// <summary>Gets the normalized declarations in ordinal job-key order.</summary>
    public IReadOnlyList<JobDeclaration> Declarations { get; }

    /// <summary>Gets the content identity of this publication.</summary>
    public string ManifestHash { get; }

    internal bool HasRecurringJobs { get; }

    /// <summary>Monotonic deployment revision for this owner. Omit only when incompatible writers are drained.</summary>
    public long? PublicationRevision { get; init; }

    /// <summary>Checks publication order while holding the durable owner lock.</summary>
    public bool CanPublish(long? acceptedRevision, string acceptedHash)
    {
        if (acceptedRevision is null) return true;
        if (PublicationRevision is null || PublicationRevision < acceptedRevision) return false;
        if (PublicationRevision == acceptedRevision && ManifestHash != acceptedHash)
            throw new InvalidOperationException($"Owner '{OwnerKey}' has conflicting declarations at revision {acceptedRevision}.");
        return true;
    }

    internal static JobOwnerSnapshot[] CreateLocal(ModuleJobSchedulerOption options,
        IReadOnlyList<LocalJobDefinition> definitions, ITypeActivationPolicy? activation)
    {
        // Discovery has already normalized the declarations. Publish an empty set when the last job is removed.
        var groups = definitions.ToLookup(static job => job.OwnerKey, StringComparer.Ordinal);
        var selected = activation?.ActiveWorkloadOwners
            ?? (groups.Count == 0 ? new[] { options.GetProjectName() } : []);
        return groups.Select(static group => group.Key).Union(selected, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(owner => new JobOwnerSnapshot(options.SchedulerScopeKey, owner,
                groups[owner].Select(static job => job.Declaration).ToArray()) { PublicationRevision = options.PublicationRevision })
            .ToArray();
    }
}

/// <summary>
/// Reports the durable effect of one owner snapshot synchronization.
/// </summary>
public sealed record JobDefinitionSyncResult
{
    /// <summary>A newer publication already owns this catalog. Its compatible jobs can still run locally.</summary>
    public bool Superseded { get; init; }

    /// <summary>Gets the accepted declaration manifest hash.</summary>
    public string ManifestHash { get; init; } = string.Empty;
    /// <summary>Gets whether declaration or presence content changed, independently of owner liveness.</summary>
    public bool ContentChanged { get; init; }
    /// <summary>
    /// Gets the number of definitions present in the latest snapshot, including previously absent definitions that
    /// returned.
    /// </summary>
    public int PresentCount { get; init; }

    /// <summary>
    /// Gets the number of previously present definitions marked absent because the latest snapshot no longer
    /// declares them.
    /// </summary>
    public int MarkedAbsentCount { get; init; }

    /// <summary>
    /// Gets the store's authoritative owner observation timestamp projected onto its definitions.
    /// </summary>
    public DateTimeOffset ObservedAtUtc { get; init; }
}

/// <summary>
/// Selects the stable ordering used for definition and operational-summary queries.
/// </summary>
public enum JobDefinitionSortField
{
    /// <summary>
    /// Sort by the operator-facing job name.
    /// </summary>
    JobName,

    /// <summary>
    /// Sort by the stable logical job key.
    /// </summary>
    JobKey,

    /// <summary>
    /// Sort by the source owner identity.
    /// </summary>
    OwnerKey,

    /// <summary>
    /// Sort by recurring or triggered job type.
    /// </summary>
    JobType,

    /// <summary>
    /// Sort by the effective disabled policy.
    /// </summary>
    IsDisabled
}

/// <summary>
/// Defines a bounded definition query with stable server-side ordering.
/// </summary>
public sealed record JobDefinitionQuery
{
    /// <summary>
    /// Gets an optional exact logical job key filter.
    /// </summary>
    public string? JobKey { get; init; }

    public string? OwnerKey { get; init; }
    public string? SearchText { get; init; }
    public JobType? JobType { get; init; }
    public bool? IsDisabled { get; init; }

    /// <summary>
    /// Gets an optional present-state filter. Absent definitions are retained for audit and are hidden only when a
    /// caller explicitly filters to present definitions.
    /// </summary>
    public bool? IsPresent { get; init; }

    /// <summary>
    /// Gets the selected server-side sort field.
    /// </summary>
    public JobDefinitionSortField SortField { get; init; } = JobDefinitionSortField.JobName;

    /// <summary>
    /// Gets whether results are returned in descending order.
    /// </summary>
    public bool SortDescending { get; init; }

    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}
