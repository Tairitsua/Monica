using Microsoft.EntityFrameworkCore;
using Monica.JobScheduler.EfCore.Entities;
using Monica.JobScheduler.Exceptions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;

namespace Monica.JobScheduler.EfCore;

/// <summary>
/// Implements the owner-snapshot definition half of the relational scheduler store.
/// </summary>
public sealed partial class EfCoreJobSchedulerStore
{
    /// <inheritdoc />
    public Task<JobDefinitionSyncResult> SyncOwnerSnapshotAsync(
        JobOwnerSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        snapshot.CoordinatorLease?.ValidatePartition(snapshot.SchedulerScopeKey, "owner:" + snapshot.OwnerKey);
        return WriteAsync(async (dbContext, token) =>
        {
            var owner = await LockOwnerAsync(dbContext, snapshot.SchedulerScopeKey, snapshot.OwnerKey, token);
            if (owner?.RetiredAtUtcTicks is not null)
                throw new InvalidOperationException($"Owner '{snapshot.OwnerKey}' is retired and cannot publish definitions.");
            var manifestHash = snapshot.ManifestHash;
            if (owner is not null && owner.ManifestHash == manifestHash)
            {
                var observedAt = await GetUtcNowAsync(dbContext, token);
                owner.LastObservedAtUtcTicks = ToTicks(observedAt);
                return new JobDefinitionSyncResult
                {
                    ManifestHash = manifestHash, ContentChanged = false,
                    PresentCount = snapshot.Declarations.Count, ObservedAtUtc = observedAt
                };
            }
            if (owner is null)
            {
                owner = new JobSchedulerOwnerEntity
                {
                    SchedulerScopeKey = snapshot.SchedulerScopeKey, OwnerKey = snapshot.OwnerKey,
                    ManifestHash = manifestHash
                };
                dbContext.SchedulerOwners.Add(owner);
                // Establish the owner mutex before touching definitions, including concurrent first publication.
                await dbContext.SaveChangesAsync(token);
            }
            // Publication is rare and owner-scoped. Lock existing gates in one sorted statement, avoiding one
            // round trip per declaration. New gates are protected by the already established owner mutex.
            List<JobExecutionGateEntity> gates;
            if (UsesNativeRowLocks(dbContext))
            {
                var sql = "SELECT * FROM " + TableSql<JobExecutionGateEntity>(dbContext)
                          + " WHERE \"SchedulerScopeKey\" = {0} AND \"OwnerKey\" = {1} ORDER BY \"JobKey\" FOR UPDATE";
                gates = await dbContext.ExecutionGates.FromSqlRaw(sql, snapshot.SchedulerScopeKey, snapshot.OwnerKey)
                    .ToListAsync(token);
            }
            else
                gates = await dbContext.ExecutionGates.Where(row => row.SchedulerScopeKey == snapshot.SchedulerScopeKey
                    && row.OwnerKey == snapshot.OwnerKey).OrderBy(row => row.JobKey).ToListAsync(token);
            var gatesByKey = gates.ToDictionary(static gate => gate.JobKey, StringComparer.Ordinal);
            var now = await GetUtcNowAsync(dbContext, token);
            owner.ManifestHash = manifestHash;
            owner.ManifestPublishedAtUtcTicks = owner.LastObservedAtUtcTicks = ToTicks(now);
            var existingEntities = await dbContext.Definitions
                .Where(item => item.SchedulerScopeKey == snapshot.SchedulerScopeKey
                               && item.OwnerKey == snapshot.OwnerKey)
                .ToListAsync(token);
            var existingByJobKey = existingEntities.ToDictionary(
                static item => item.JobKey,
                StringComparer.Ordinal);
            var existingCursors = (await dbContext.RecurringCursors
                .Where(item => item.SchedulerScopeKey == snapshot.SchedulerScopeKey
                               && item.OwnerKey == snapshot.OwnerKey)
                .ToListAsync(token))
                .ToDictionary(static item => item.JobKey, StringComparer.Ordinal);

            var markedAbsent = 0;
            var presentKeys = snapshot.Declarations
                .Select(static declaration => declaration.JobKey)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var entity in existingEntities.Where(item => !presentKeys.Contains(item.JobKey)))
            {
                if (entity.IsPresent)
                {
                    markedAbsent++;
                    entity.IsPresent = false;
                    entity.AbsentSinceUtcTicks = ToTicks(now);
                    entity.LastObservedAtUtcTicks = ToTicks(now);
                }
                if (existingCursors.Remove(entity.JobKey, out var cursor))
                {
                    dbContext.RecurringCursors.Remove(cursor);
                }
            }

            foreach (var declaration in snapshot.Declarations)
            {
                var declarationJson = Serialize(declaration);
                JobDefinitionEntity entity;
                if (existingByJobKey.TryGetValue(declaration.JobKey, out var existing))
                {
                    entity = existing;
                    if (entity.IsPresent && entity.DeclarationJson == declarationJson)
                    {
                        continue;
                    }
                }
                else
                {
                    entity = new JobDefinitionEntity
                    {
                        SchedulerScopeKey = snapshot.SchedulerScopeKey,
                        OwnerKey = snapshot.OwnerKey,
                        JobKey = declaration.JobKey,
                        PolicyOverridesJson = Serialize(new JobPolicyOverrides()),
                        PolicyConcurrencyStamp = NewToken(),
                        PolicyUpdatedAtUtcTicks = ToTicks(now),
                        ConcurrencyToken = NewVersion()
                    };
                    dbContext.Definitions.Add(entity);
                }

                // Declaration fields follow the code; operator policy is sticky and never overwritten by a sync.
                entity.DeclarationJson = declarationJson;
                entity.IsPresent = true;
                entity.AbsentSinceUtcTicks = null;
                entity.LastObservedAtUtcTicks = ToTicks(now);
                var definition = ToDefinition(entity, declaration);
                ApplyProjection(entity, definition);
                ApplyEffectiveConcurrency(dbContext, definition, gatesByKey.GetValueOrDefault(declaration.JobKey));
                ApplyCursor(dbContext, definition, existingCursors.GetValueOrDefault(declaration.JobKey), now);
            }

            return new JobDefinitionSyncResult
            {
                ManifestHash = manifestHash,
                ContentChanged = true,
                PresentCount = snapshot.Declarations.Count,
                MarkedAbsentCount = markedAbsent,
                ObservedAtUtc = now
            };
        }, cancellationToken, snapshot.CoordinatorLease);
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
        return ReadAsync(async (dbContext, token) =>
        {
            var entity = await dbContext.Definitions.AsNoTracking().SingleOrDefaultAsync(
                item => item.SchedulerScopeKey == schedulerScopeKey
                        && item.OwnerKey == ownerKey
                        && item.JobKey == jobKey,
                token);
            if (entity is null) return null;
            var observed = await dbContext.SchedulerOwners.AsNoTracking()
                .Where(row => row.SchedulerScopeKey == schedulerScopeKey && row.OwnerKey == ownerKey)
                .Select(row => (long?)row.LastObservedAtUtcTicks).SingleOrDefaultAsync(token);
            return ToDefinition(entity) with { LastObservedAtUtc = FromTicks(observed ?? entity.LastObservedAtUtcTicks) };
        }, cancellationToken);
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
        return ReadAsync(async (dbContext, token) =>
        {
            var filtered = FilterDefinitions(dbContext, schedulerScopeKey, query);
            var totalCount = await filtered.CountAsync(token);
            var ordered = OrderDefinitions(filtered, query);
            var entities = await ordered
                .Skip((query.PageNumber - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToListAsync(token);
            var owners = entities.Select(row => row.OwnerKey).Distinct().ToArray();
            var observed = await dbContext.SchedulerOwners.AsNoTracking()
                .Where(row => row.SchedulerScopeKey == schedulerScopeKey && owners.Contains(row.OwnerKey))
                .ToDictionaryAsync(row => row.OwnerKey, row => row.LastObservedAtUtcTicks, token);
            return new QueryResult<JobDefinition>(entities.Select(row => ToDefinition(row) with
            {
                LastObservedAtUtc = FromTicks(observed.GetValueOrDefault(row.OwnerKey, row.LastObservedAtUtcTicks))
            }).ToList(), totalCount);
        }, cancellationToken);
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
        return WriteJobAsync(schedulerScopeKey, ownerKey, jobKey, async (dbContext, gate, token) =>
        {
            var now = await GetUtcNowAsync(dbContext, token);
            var entity = await dbContext.Definitions.SingleOrDefaultAsync(
                item => item.SchedulerScopeKey == schedulerScopeKey
                        && item.OwnerKey == ownerKey
                        && item.JobKey == jobKey,
                token)
                ?? throw new JobDefinitionNotFoundException(
                    $"Job '{ownerKey}/{jobKey}' was not found in scope '{schedulerScopeKey}'.");
            var current = ToPolicy(entity);
            var normalizedOverrides = change.Overrides.Normalize();
            if (!string.Equals(current.ConcurrencyStamp, change.ExpectedConcurrencyStamp, StringComparison.Ordinal))
            {
                throw new JobPolicyConcurrencyException(jobKey);
            }

            var declaration = Deserialize<JobDeclaration>(entity.DeclarationJson);
            normalizedOverrides.Validate(declaration, current.Overrides);

            var replacement = new JobPolicy
            {
                Overrides = normalizedOverrides,
                ConcurrencyStamp = NewToken(),
                UpdatedAtUtc = now
            };
            entity.PolicyOverridesJson = Serialize(normalizedOverrides);
            entity.PolicyConcurrencyStamp = replacement.ConcurrencyStamp;
            entity.PolicyUpdatedAtUtcTicks = ToTicks(now);
            var definition = ToDefinition(entity, declaration) with { Policy = replacement };
            ApplyProjection(entity, definition);
            ApplyEffectiveConcurrency(dbContext, definition, gate);
            if (definition.IsPresent && declaration.JobType == JobType.Recurring)
            {
                var cursor = await LoadCursorAsync(dbContext, new RecurringScheduleCursorKey
                {
                    SchedulerScopeKey = schedulerScopeKey, OwnerKey = ownerKey, JobKey = jobKey
                }, token);
                ApplyCursor(dbContext, definition, cursor, now);
            }
            return replacement;
        }, cancellationToken);
    }

    private static IQueryable<JobDefinitionEntity> FilterDefinitions(
        JobSchedulerDbContext dbContext,
        string schedulerScopeKey,
        JobDefinitionQuery query)
    {
        var filtered = dbContext.Definitions.AsNoTracking()
            .Where(item => item.SchedulerScopeKey == schedulerScopeKey);
        if (!string.IsNullOrWhiteSpace(query.JobKey))
        {
            filtered = filtered.Where(item => item.JobKey == query.JobKey);
        }
        if (!string.IsNullOrWhiteSpace(query.OwnerKey))
        {
            filtered = filtered.Where(item => item.OwnerKey == query.OwnerKey);
        }
        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            var search = query.SearchText.ToLower();
            filtered = filtered.Where(item =>
                item.JobKey.ToLower().Contains(search)
                || item.JobName.ToLower().Contains(search)
                || (item.Description != null && item.Description.ToLower().Contains(search)));
        }
        if (query.JobType is { } jobType)
        {
            filtered = filtered.Where(item => item.JobType == jobType);
        }
        if (query.IsDisabled is { } isDisabled)
        {
            filtered = filtered.Where(item => item.IsDisabled == isDisabled);
        }
        if (query.IsPresent is { } isPresent)
        {
            filtered = filtered.Where(item => item.IsPresent == isPresent);
        }

        return filtered;
    }

    private static IOrderedQueryable<JobDefinitionEntity> OrderDefinitions(
        IQueryable<JobDefinitionEntity> filtered,
        JobDefinitionQuery query)
    {
        var ordered = query.SortField switch
        {
            JobDefinitionSortField.JobName => Order(filtered, query, item => item.JobName),
            JobDefinitionSortField.JobKey => Order(filtered, query, item => item.JobKey),
            JobDefinitionSortField.OwnerKey => Order(filtered, query, item => item.OwnerKey),
            JobDefinitionSortField.JobType => Order(filtered, query, item => item.JobType),
            JobDefinitionSortField.IsDisabled => Order(filtered, query, item => item.IsDisabled),
            _ => throw new ArgumentOutOfRangeException(nameof(query), query.SortField, "Unsupported sort field.")
        };
        return ordered
            .ThenBy(item => item.OwnerKey)
            .ThenBy(item => item.JobKey);
    }

    private static IOrderedQueryable<JobDefinitionEntity> Order<TKey>(
        IQueryable<JobDefinitionEntity> filtered,
        JobDefinitionQuery query,
        System.Linq.Expressions.Expression<Func<JobDefinitionEntity, TKey>> selector) =>
        query.SortDescending
            ? filtered.OrderByDescending(selector)
            : filtered.OrderBy(selector);

    private static void ApplyEffectiveConcurrency(JobSchedulerDbContext dbContext,
        JobDefinition definition, JobExecutionGateEntity? gate)
    {
        if (gate is null)
        {
            gate = new JobExecutionGateEntity
            {
                SchedulerScopeKey = definition.SchedulerScopeKey,
                OwnerKey = definition.OwnerKey,
                JobKey = definition.Declaration.JobKey,
                ConcurrencyToken = NewVersion()
            };
            dbContext.ExecutionGates.Add(gate);
        }

        gate.MaxConcurrency = definition.EffectiveConfiguration.MaxConcurrency;
    }

    private static JobDefinition ToDefinition(JobDefinitionEntity entity)
    {
        return ToDefinition(entity, Deserialize<JobDeclaration>(entity.DeclarationJson));
    }

    private static JobDefinition ToDefinition(JobDefinitionEntity entity, JobDeclaration declaration) => new()
    {
        SchedulerScopeKey = entity.SchedulerScopeKey,
        OwnerKey = entity.OwnerKey,
        Declaration = declaration,
        Policy = ToPolicy(entity),
        IsPresent = entity.IsPresent,
        AbsentSinceUtc = FromTicks(entity.AbsentSinceUtcTicks),
        LastObservedAtUtc = FromTicks(entity.LastObservedAtUtcTicks)
    };

    private static JobPolicy ToPolicy(JobDefinitionEntity entity) => new()
    {
        Overrides = Deserialize<JobPolicyOverrides>(entity.PolicyOverridesJson),
        ConcurrencyStamp = entity.PolicyConcurrencyStamp,
        UpdatedAtUtc = FromTicks(entity.PolicyUpdatedAtUtcTicks)
    };

    private static void ApplyProjection(JobDefinitionEntity entity, JobDefinition definition)
    {
        var effective = definition.EffectiveConfiguration;
        entity.JobName = effective.JobName;
        entity.Description = effective.Description;
        entity.JobType = definition.Declaration.JobType;
        entity.IsDisabled = effective.IsDisabled;
    }
}
