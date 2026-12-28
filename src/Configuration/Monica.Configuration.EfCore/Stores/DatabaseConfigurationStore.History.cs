using Microsoft.EntityFrameworkCore;
using Monica.Configuration.Abstractions;
using Monica.Configuration.EfCore.DbContext;
using Monica.Configuration.EfCore.Entities;
using Monica.Configuration.EfCore.Stores.Support;
using Monica.Configuration.Models;

namespace Monica.Configuration.EfCore.Stores;

internal sealed partial class DatabaseConfigurationStore
{
    private const int HISTORY_ID_QUERY_BATCH_SIZE = 500;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConfigurationValueHistory>> QueryHistoryAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? definitionKey,
        LogicalPath? logicalPath,
        string? mutationGroupId,
        CancellationToken cancellationToken)
    {
        return await database.ExecuteAsync(async (dbContext, token) =>
        {
            var entities = await ApplyHistoryFilters(
                    dbContext.ConfigurationValueHistories.AsNoTracking(),
                    from,
                    to,
                    definitionKey,
                    logicalPath,
                    mutationGroupId)
                .OrderByDescending(history => history.ModifiedTime)
                .ThenByDescending(history => history.Version)
                .ThenByDescending(history => history.HistoryId)
                .ToArrayAsync(token);
            return entities.Select(ConfigurationHistoryMapper.ToHistory).ToArray();
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigurationHistoryPageResult> QueryHistoryPageAsync(
        ConfigurationHistoryPageRequest request,
        CancellationToken cancellationToken)
    {
        request.Validate();
        return await database.ExecuteAsync(async (dbContext, token) =>
        {
            var historyQuery = ApplyHistoryFilters(
                dbContext.ConfigurationValueHistories.AsNoTracking(),
                request.From,
                request.To,
                request.DefinitionKey,
                request.LogicalPath,
                    request.MutationGroupId);
            var groups = historyQuery.GroupBy(row => row.MutationGroupId)
                .Select(group => new { GroupId = group.Key, ModifiedTime = group.Max(row => row.ModifiedTime) });
            if (request.Cursor is { } cursor)
            {
                var time = cursor.ModifiedTime.UtcDateTime;
                groups = groups.Where(group => group.ModifiedTime < time ||
                    group.ModifiedTime == time && string.Compare(group.GroupId, cursor.GroupId) < 0);
            }

            var candidates = await groups.OrderByDescending(group => group.ModifiedTime)
                .ThenByDescending(group => group.GroupId)
                .Take(request.PageSize + 1)
                .ToArrayAsync(token);
            var selectedUnits = candidates.Take(request.PageSize).ToArray();
            if (selectedUnits.Length == 0)
            {
                return new ConfigurationHistoryPageResult
                {
                    Items = [],
                    NextCursor = null,
                    HasMore = false
                };
            }

            var groupIds = selectedUnits.Select(group => group.GroupId).ToArray();
            var entities = await historyQuery
                .Where(history => groupIds.Contains(history.MutationGroupId))
                .OrderByDescending(history => history.ModifiedTime)
                .ThenByDescending(history => history.Version)
                .ThenByDescending(history => history.HistoryId)
                .ToArrayAsync(token);
            var hasMore = candidates.Length > request.PageSize;
            var lastUnit = selectedUnits[^1];
            return new ConfigurationHistoryPageResult
            {
                Items = entities.Select(ConfigurationHistoryMapper.ToHistory).ToArray(),
                NextCursor = hasMore
                    ? new ConfigurationHistoryCursor
                    {
                        ModifiedTime = ConfigurationPersistenceValueConverter.ToUtcOffset(lastUnit.ModifiedTime),
                        GroupId = lastUnit.GroupId
                    }
                    : null,
                HasMore = hasMore
            };
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigurationValueHistory?> GetHistoryByIdAsync(
        string historyId,
        CancellationToken cancellationToken)
    {
        return await database.ExecuteAsync(async (dbContext, token) =>
        {
            var entity = await dbContext.ConfigurationValueHistories
                .AsNoTracking()
                .FirstOrDefaultAsync(history => history.HistoryId == historyId, token);
            return entity is null ? null : ConfigurationHistoryMapper.ToHistory(entity);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConfigurationValueHistory>> GetHistoriesByIdsAsync(
        IReadOnlyCollection<string> historyIds,
        CancellationToken cancellationToken)
    {
        if (historyIds.Count == 0)
        {
            return [];
        }

        var distinctIds = historyIds.Distinct(StringComparer.Ordinal).ToArray();
        return await database.ExecuteAsync(async (dbContext, token) =>
        {
            var histories = new List<ConfigurationValueHistory>(distinctIds.Length);
            foreach (var idBatch in distinctIds.Chunk(HISTORY_ID_QUERY_BATCH_SIZE))
            {
                var entities = await dbContext.ConfigurationValueHistories
                    .AsNoTracking()
                    .Where(history => idBatch.Contains(history.HistoryId))
                    .ToArrayAsync(token);
                histories.AddRange(entities.Select(ConfigurationHistoryMapper.ToHistory));
            }

            return histories;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConfigurationMutationGroup>> ListGroupsAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? definitionKey,
        CancellationToken cancellationToken)
    {
        return await database.ExecuteAsync(async (dbContext, token) =>
        {
            var groups = await ApplyGroupFilters(
                    dbContext.ConfigurationMutationGroups.AsNoTracking(),
                    dbContext,
                    from,
                    to,
                    definitionKey)
                .OrderByDescending(group => group.CreatedTime)
                .ThenByDescending(group => group.GroupId)
                .ToArrayAsync(token);
            return groups.Select(ConfigurationHistoryMapper.ToGroup).ToArray();
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigurationMutationGroupPageResult> QueryGroupsPageAsync(
        ConfigurationMutationGroupPageRequest request,
        CancellationToken cancellationToken)
    {
        request.Validate();
        return await database.ExecuteAsync(async (dbContext, token) =>
        {
            var query = ApplyGroupFilters(
                dbContext.ConfigurationMutationGroups.AsNoTracking(),
                dbContext,
                request.From,
                request.To,
                request.DefinitionKey);
            if (request.Cursor is { } cursor)
            {
                var cursorTime = cursor.CreatedTime.UtcDateTime;
                query = query.Where(group =>
                    group.CreatedTime < cursorTime
                    || group.CreatedTime == cursorTime
                    && string.Compare(group.GroupId, cursor.GroupId) < 0);
            }

            var candidates = await query
                .OrderByDescending(group => group.CreatedTime)
                .ThenByDescending(group => group.GroupId)
                .Take(request.PageSize + 1)
                .ToArrayAsync(token);
            var selectedGroups = candidates.Take(request.PageSize).ToArray();
            var hasMore = candidates.Length > request.PageSize;
            var lastGroup = selectedGroups.LastOrDefault();
            return new ConfigurationMutationGroupPageResult
            {
                Items = selectedGroups.Select(ConfigurationHistoryMapper.ToGroup).ToArray(),
                NextCursor = hasMore && lastGroup is not null
                    ? new ConfigurationMutationGroupCursor
                    {
                        CreatedTime = ConfigurationPersistenceValueConverter.ToUtcOffset(lastGroup.CreatedTime),
                        GroupId = lastGroup.GroupId
                    }
                    : null,
                HasMore = hasMore
            };
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ConfigurationMutationGroup?> GetGroupAsync(
        string groupId,
        CancellationToken cancellationToken)
    {
        return await database.ExecuteAsync(async (dbContext, token) =>
        {
            var entity = await dbContext.ConfigurationMutationGroups
                .AsNoTracking()
                .FirstOrDefaultAsync(group => group.GroupId == groupId, token);
            return entity is null ? null : ConfigurationHistoryMapper.ToGroup(entity);
        }, cancellationToken);
    }

    private static IQueryable<ConfigurationValueHistoryEntity> ApplyHistoryFilters(
        IQueryable<ConfigurationValueHistoryEntity> query,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? definitionKey,
        LogicalPath? logicalPath,
        string? mutationGroupId)
    {
        if (from is not null)
        {
            var fromUtc = from.Value.UtcDateTime;
            query = query.Where(history => history.ModifiedTime >= fromUtc);
        }

        if (to is not null)
        {
            var toUtc = to.Value.UtcDateTime;
            query = query.Where(history => history.ModifiedTime <= toUtc);
        }

        if (!string.IsNullOrWhiteSpace(definitionKey))
        {
            var definitionIdentity = ConfigurationDefinitionKey.Normalize(definitionKey);
            query = query.Where(history => history.DefinitionKey == definitionIdentity);
        }

        if (logicalPath is not null)
        {
            var canonicalPath = logicalPath.ToCanonicalString();
            query = query.Where(history => history.LogicalPath == canonicalPath);
        }

        if (!string.IsNullOrWhiteSpace(mutationGroupId))
        {
            query = query.Where(history => history.MutationGroupId == mutationGroupId);
        }

        return query;
    }

    private static IQueryable<ConfigurationMutationGroupEntity> ApplyGroupFilters(
        IQueryable<ConfigurationMutationGroupEntity> query,
        ConfigurationDbContext dbContext,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? definitionKey)
    {
        if (from is not null)
        {
            var fromUtc = from.Value.UtcDateTime;
            query = query.Where(group => group.CreatedTime >= fromUtc);
        }

        if (to is not null)
        {
            var toUtc = to.Value.UtcDateTime;
            query = query.Where(group => group.CreatedTime <= toUtc);
        }

        if (!string.IsNullOrWhiteSpace(definitionKey))
        {
            var definitionIdentity = ConfigurationDefinitionKey.Normalize(definitionKey);
            query = query.Where(group => dbContext.ConfigurationValueHistories.Any(history =>
                history.MutationGroupId == group.GroupId
                && history.DefinitionKey == definitionIdentity));
        }

        return query;
    }
}
