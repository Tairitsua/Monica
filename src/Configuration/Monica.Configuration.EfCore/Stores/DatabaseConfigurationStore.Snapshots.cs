using System.Data;
using Microsoft.EntityFrameworkCore;
using Monica.Configuration.Abstractions;
using Monica.Configuration.EfCore.DbContext;
using Monica.Configuration.EfCore.Entities;
using Monica.Configuration.EfCore.Stores.Support;
using Monica.Configuration.Models;

namespace Monica.Configuration.EfCore.Stores;

internal sealed partial class DatabaseConfigurationStore
{
    public Task<ConfigurationSnapshotDetail> CaptureStoreSnapshotAsync(ConfigurationSnapshotWrite scope,
        CancellationToken cancellationToken) =>
        database.ExecuteAsync(async (context, token) =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            var snapshot = await CaptureStoreSnapshotAsync(context, scope, token);
            await transaction.CommitAsync(token);
            return snapshot;
        }, cancellationToken);

    private static async Task<ConfigurationSnapshotDetail> CaptureStoreSnapshotAsync(ConfigurationDbContext context,
        ConfigurationSnapshotWrite scope, CancellationToken token)
    {
        var keys = scope.Definitions.Select(entry => Key(entry.DefinitionKey)).ToArray();
        var values = await context.ConfigurationEffectiveValues.AsNoTracking()
            .Where(entity => keys.Contains(entity.DefinitionKey))
            .ToDictionaryAsync(entity => entity.DefinitionKey, entity => entity.Json, token);
        return await AppendSnapshotAsync(context, scope with
        {
            Definitions = scope.Definitions.Select(entry => entry with
            {
                RawJson = values.GetValueOrDefault(Key(entry.DefinitionKey))
            }).ToArray()
        }, token);
    }

    public Task<ConfigurationSnapshotDetail> AppendSnapshotAsync(
        ConfigurationSnapshotWrite request,
        CancellationToken cancellationToken)
    {
        return database.ExecuteAsync(async (context, token) =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(token);
            var snapshot = await AppendSnapshotAsync(context, request, token);
            await transaction.CommitAsync(token);
            return snapshot;
        }, cancellationToken);
    }

    private static async Task<ConfigurationSnapshotDetail> AppendSnapshotAsync(ConfigurationDbContext context,
        ConfigurationSnapshotWrite request, CancellationToken token)
    {
        var entity = ConfigurationSnapshotMapper.ToEntity(CreateSummary(0, request));
        context.ConfigurationSnapshots.Add(entity);
        await context.SaveChangesAsync(token);
        var snapshotId = entity.Version;
        context.ConfigurationSnapshotDocuments.AddRange(request.Definitions.Select(definition =>
            ConfigurationSnapshotMapper.ToEntity(snapshotId, definition)));
        await context.SaveChangesAsync(token);
        return new ConfigurationSnapshotDetail
        {
            Summary = ConfigurationSnapshotMapper.ToSummary(entity),
            Definitions = request.Definitions.Select(definition => definition with { DefinitionKey = Key(definition.DefinitionKey) }).ToArray()
        };
    }

    public async Task<IReadOnlyList<ConfigurationSnapshotSummary>> ListSnapshotsAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? definitionKey,
        int limit,
        CancellationToken cancellationToken,
        long? beforeId = null)
    {
        return await database.ExecuteAsync(async (dbContext, token) =>
        {
            var query = dbContext.ConfigurationSnapshots.AsNoTracking();
            if (beforeId is not null) query = query.Where(snapshot => snapshot.Version < beforeId.Value);
            if (from is not null)
            {
                var fromUtc = from.Value.UtcDateTime;
                query = query.Where(snapshot => snapshot.CreatedTime >= fromUtc);
            }

            if (to is not null)
            {
                var toUtc = to.Value.UtcDateTime;
                query = query.Where(snapshot => snapshot.CreatedTime <= toUtc);
            }

            if (!string.IsNullOrWhiteSpace(definitionKey))
            {
                var definitionIdentity = ConfigurationDefinitionKey.Normalize(definitionKey);
                query = query.Where(snapshot => dbContext.ConfigurationSnapshotDocuments.Any(document =>
                    document.Version == snapshot.Version
                    && document.DefinitionKey == definitionIdentity));
            }

            var summaries = await query
                .OrderByDescending(snapshot => snapshot.Version)
                .Take(Math.Clamp(limit, 1, 500))
                .ToArrayAsync(token);
            return summaries.Select(ConfigurationSnapshotMapper.ToSummary).ToArray();
        }, cancellationToken);
    }

    public Task<ConfigurationSnapshotDetail?> GetSnapshotAsync(
        long snapshotId,
        CancellationToken cancellationToken)
    {
        return database.ExecuteAsync(
            (dbContext, token) => LoadSnapshotAsync(
                dbContext,
                dbContext.ConfigurationSnapshots.Where(candidate => candidate.Version == snapshotId),
                token),
            cancellationToken);
    }

    public Task<ConfigurationSnapshotDetail?> GetSnapshotByMutationGroupAsync(
        string mutationGroupId,
        CancellationToken cancellationToken)
    {
        return database.ExecuteAsync(
            (dbContext, token) => LoadSnapshotAsync(
                dbContext,
                dbContext.ConfigurationSnapshots.Where(candidate =>
                    candidate.MutationGroupId == mutationGroupId),
                token),
            cancellationToken);
    }

    public async Task DeleteSnapshotAsync(long snapshotId, CancellationToken cancellationToken, bool protectLatest = false)
    {
        await database.ExecuteResilientAsync(async (context, token) =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            var summary = await context.ConfigurationSnapshots.SingleOrDefaultAsync(entity => entity.Version == snapshotId, token)
                ?? throw new KeyNotFoundException($"Configuration snapshot '{snapshotId}' was not found.");
            if (protectLatest && snapshotId == await context.ConfigurationSnapshots.MaxAsync(entity => entity.Version, token))
                throw new InvalidOperationException("The latest configuration snapshot cannot be deleted.");
            await context.ConfigurationSnapshotDocuments.Where(document => document.Version == snapshotId).ExecuteDeleteAsync(token);
            context.ConfigurationSnapshots.Remove(summary);
            await context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return true;
        }, cancellationToken);
    }

    private static ConfigurationSnapshotSummary CreateSummary(
        long snapshotId,
        ConfigurationSnapshotWrite request)
    {
        return new ConfigurationSnapshotSummary
        {
            SnapshotId = snapshotId,
            MutationGroupId = request.MutationGroupId,
            TriggerDefinitionKeys = ConfigurationSnapshotMapper.NormalizeKeys(request.TriggerDefinitionKeys),
            DefinitionKeys = ConfigurationSnapshotMapper.NormalizeKeys(
                request.Definitions.Select(static definition => definition.DefinitionKey)),
            DefinitionCount = request.Definitions.Count,
            CreatedTime = request.CreatedTime,
            ModifierId = request.ModifierId,
            ModifierName = request.ModifierName,
            Reason = request.Reason
        };
    }

    private static async Task<ConfigurationSnapshotDetail?> LoadSnapshotAsync(
        ConfigurationDbContext dbContext,
        IQueryable<ConfigurationSnapshotEntity> summaryQuery,
        CancellationToken cancellationToken)
    {
        var summaryEntity = await summaryQuery
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        if (summaryEntity is null)
        {
            return null;
        }

        var documents = await dbContext.ConfigurationSnapshotDocuments
            .AsNoTracking()
            .Where(document => document.Version == summaryEntity.Version)
            .OrderBy(document => document.DisplayName)
            .ThenBy(document => document.DefinitionKey)
            .ToArrayAsync(cancellationToken);
        return new ConfigurationSnapshotDetail
        {
            Summary = ConfigurationSnapshotMapper.ToSummary(summaryEntity),
            Definitions = documents.Select(ConfigurationSnapshotMapper.ToDefinitionSnapshot).ToArray()
        };
    }
}
