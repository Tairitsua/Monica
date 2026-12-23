using Monica.JobScheduler.Exceptions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.Providers;

/// <summary>
/// Implements the owner-snapshot definition half of the volatile scheduler store.
/// </summary>
public sealed partial class InMemoryJobSchedulerStore
{
    private readonly Dictionary<DefinitionKey, JobDefinition> _definitions = [];

    /// <inheritdoc />
    public Task<JobDefinitionSyncResult> SyncOwnerSnapshotAsync(
        JobOwnerSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var now = UtcNow;
            var identity = (snapshot.SchedulerScopeKey, snapshot.OwnerKey);
            if (_retiredOwners.ContainsKey(identity))
                throw new InvalidOperationException($"Owner '{snapshot.OwnerKey}' is retired and cannot publish definitions.");
            var manifestHash = snapshot.ManifestHash;
            if (_owners.TryGetValue(identity, out var owner) && !snapshot.CanPublish(owner.Revision, owner.Hash))
                return Task.FromResult(new JobDefinitionSyncResult
                {
                    Superseded = true, ManifestHash = owner.Hash, ObservedAtUtc = owner.Observed
                });
            if (owner.Hash == manifestHash)
            {
                _owners[identity] = (manifestHash, now, owner.Published, snapshot.PublicationRevision);
                return Task.FromResult(new JobDefinitionSyncResult
                {
                    ManifestHash = manifestHash, ContentChanged = false,
                    PresentCount = snapshot.Declarations.Count, ObservedAtUtc = now
                });
            }
            // Compute every prospective cursor before changing any state. A failed schedule leaves the
            // previous owner and definitions intact just like a rolled-back relational publication.
            var updates = snapshot.Declarations.ToDictionary(job => job.JobKey, job =>
            {
                var key = new DefinitionKey(snapshot.SchedulerScopeKey, snapshot.OwnerKey, job.JobKey);
                var previous = _definitions.GetValueOrDefault(key);
                var definition = new JobDefinition
                {
                    SchedulerScopeKey = snapshot.SchedulerScopeKey, OwnerKey = snapshot.OwnerKey, Declaration = job,
                    SkippedCount = previous?.SkippedCount ?? 0, LastSkippedAtUtc = previous?.LastSkippedAtUtc,
                    Policy = previous?.Policy ?? CreateDefaultPolicy(now),
                    IsPresent = true, LastObservedAtUtc = now
                };
                return (Definition: definition, Cursor: ProjectCursor(definition, now));
            }, StringComparer.Ordinal);
            var absent = _definitions.Values.Where(definition => definition.IsPresent
                && definition.SchedulerScopeKey == snapshot.SchedulerScopeKey && definition.OwnerKey == snapshot.OwnerKey
                && !updates.ContainsKey(definition.Declaration.JobKey)).ToArray();

            _owners[identity] = (manifestHash, now, now, snapshot.PublicationRevision);
            foreach (var existing in absent)
            {
                var key = DefinitionKeyOf(existing);
                _definitions[key] = existing with { IsPresent = false, LastObservedAtUtc = now, AbsentSinceUtc = now };
                _recurringCursors.Remove(key);
            }
            foreach (var (definition, cursor) in updates.Values)
                ApplyDefinition(definition, cursor);

            return Task.FromResult(new JobDefinitionSyncResult
            {
                ManifestHash = manifestHash,
                ContentChanged = true,
                PresentCount = snapshot.Declarations.Count,
                MarkedAbsentCount = absent.Length,
                ObservedAtUtc = now
            });
        }
    }

    /// <inheritdoc />
    public Task<JobDefinition?> GetDefinitionAsync(
        string schedulerScopeKey,
        string ownerKey,
        string jobKey,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ValidateIdentity(ownerKey, nameof(ownerKey));
        JobSchedulerIdentity.ValidateJobKey(jobKey, nameof(jobKey));
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var definition = _definitions.GetValueOrDefault(new DefinitionKey(schedulerScopeKey, ownerKey, jobKey));
            return Task.FromResult(definition is null ? null : WithOwnerObservationUnsafe(definition));
        }
    }

    /// <inheritdoc />
    public Task<QueryResult<JobDefinition>> QueryDefinitionsAsync(
        string schedulerScopeKey,
        JobDefinitionQuery query,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ArgumentNullException.ThrowIfNull(query);
        if (query.PageNumber < 1 || query.PageSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(query), "Page number and size must be positive.");
        }
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var filtered = FilterDefinitions(GetScopeDefinitions(schedulerScopeKey), query);
            var ordered = filtered.ApplyDefinitionOrdering(query).ToArray();
            var page = ordered
                .Skip((query.PageNumber - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToList();
            return Task.FromResult(new QueryResult<JobDefinition>(page, ordered.Length));
        }
    }

    /// <inheritdoc />
    public Task<JobPolicy> UpdatePolicyAsync(
        string schedulerScopeKey,
        string ownerKey,
        string jobKey,
        JobPolicyChange change,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(schedulerScopeKey, nameof(schedulerScopeKey));
        ValidateIdentity(ownerKey, nameof(ownerKey));
        JobSchedulerIdentity.ValidateJobKey(jobKey, nameof(jobKey));
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(change.Overrides);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var definition = ResolveDefinitionUnsafe(schedulerScopeKey, ownerKey, jobKey);
            var normalizedOverrides = change.Overrides.Normalize();
            if (!string.Equals(
                    definition.Policy.ConcurrencyStamp,
                    change.ExpectedConcurrencyStamp,
                    StringComparison.Ordinal))
            {
                throw new JobPolicyConcurrencyException(jobKey);
            }

            normalizedOverrides.Validate(definition.Declaration, definition.Policy.Overrides);

            var updatedAtUtc = UtcNow;
            var replacement = new JobPolicy
            {
                Overrides = normalizedOverrides,
                ConcurrencyStamp = CreateConcurrencyStamp(),
                UpdatedAtUtc = updatedAtUtc
            };
            var updated = definition with { Policy = replacement };
            ApplyDefinition(updated, ProjectCursor(updated, updatedAtUtc));
            return Task.FromResult(replacement);
        }
    }

    private RecurringScheduleCursor? ProjectCursor(JobDefinition definition, DateTimeOffset now) =>
        RecurringScheduleCursor.Reconcile(definition, _recurringCursors.GetValueOrDefault(DefinitionKeyOf(definition)),
            now, _manual);

    private void ApplyDefinition(JobDefinition definition, RecurringScheduleCursor? cursor)
    {
        var key = DefinitionKeyOf(definition);
        _definitions[key] = definition;
        if (cursor is null) _recurringCursors.Remove(key);
        else _recurringCursors[key] = cursor;
    }

    internal JobDefinition ResolveDefinitionUnsafe(string schedulerScopeKey, string ownerKey, string jobKey)
    {
        return _definitions.TryGetValue(
                   new DefinitionKey(schedulerScopeKey, ownerKey, jobKey),
                   out var definition)
            ? definition
            : throw new JobDefinitionNotFoundException(
                $"Job '{ownerKey}/{jobKey}' was not found in scope '{schedulerScopeKey}'.");
    }

    internal JobDefinition ResolvePresentDefinitionUnsafe(string schedulerScopeKey, string ownerKey, string jobKey)
    {
        var definition = ResolveDefinitionUnsafe(schedulerScopeKey, ownerKey, jobKey);
        if (!definition.IsPresent)
        {
            throw new JobDefinitionNotFoundException(
                $"Job '{ownerKey}/{jobKey}' is absent from the latest owner snapshot in scope '{schedulerScopeKey}'.");
        }

        return definition;
    }

    internal static JobPolicy CreateDefaultPolicy(DateTimeOffset now) => new()
    {
        Overrides = new JobPolicyOverrides(),
        ConcurrencyStamp = CreateConcurrencyStamp(),
        UpdatedAtUtc = now
    };

    private static string CreateConcurrencyStamp() => Guid.NewGuid().ToString("N");

    private IEnumerable<JobDefinition> GetScopeDefinitions(string schedulerScopeKey)
    {
        return _definitions.Values.Where(definition => string.Equals(
            definition.SchedulerScopeKey,
            schedulerScopeKey,
            StringComparison.Ordinal)).Select(WithOwnerObservationUnsafe);
    }

    private static IEnumerable<JobDefinition> FilterDefinitions(
        IEnumerable<JobDefinition> definitions,
        JobDefinitionQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.JobKey))
        {
            definitions = definitions.Where(item =>
                string.Equals(item.Declaration.JobKey, query.JobKey, StringComparison.Ordinal));
        }
        if (!string.IsNullOrWhiteSpace(query.OwnerKey))
        {
            definitions = definitions.Where(item =>
                string.Equals(item.OwnerKey, query.OwnerKey, StringComparison.Ordinal));
        }
        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            definitions = definitions.Where(item =>
                item.Declaration.JobKey.Contains(query.SearchText, StringComparison.OrdinalIgnoreCase)
                || item.EffectiveConfiguration.JobName.Contains(query.SearchText, StringComparison.OrdinalIgnoreCase)
                || item.EffectiveConfiguration.Description?.Contains(
                    query.SearchText,
                    StringComparison.OrdinalIgnoreCase) == true);
        }
        if (query.JobType is { } jobType)
        {
            definitions = definitions.Where(item => item.Declaration.JobType == jobType);
        }
        if (query.IsDisabled is { } isDisabled)
        {
            definitions = definitions.Where(item => item.IsDisabled == isDisabled);
        }
        if (query.IsPresent is { } isPresent)
        {
            definitions = definitions.Where(item => item.IsPresent == isPresent);
        }

        return definitions;
    }

    private static DefinitionKey DefinitionKeyOf(JobDefinition definition) =>
        new(definition.SchedulerScopeKey, definition.OwnerKey, definition.Declaration.JobKey);

    internal readonly record struct DefinitionKey(string SchedulerScopeKey, string OwnerKey, string JobKey);
    private JobDefinition WithOwnerObservationUnsafe(JobDefinition definition) =>
        _owners.TryGetValue((definition.SchedulerScopeKey, definition.OwnerKey), out var owner)
            ? definition with { LastObservedAtUtc = owner.Observed } : definition;

}
