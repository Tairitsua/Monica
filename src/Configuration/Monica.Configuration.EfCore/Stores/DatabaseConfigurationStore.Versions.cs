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
    public Task<ConfigurationUnifiedVersionSnapshot> AppendVersionAsync(
        ConfigurationUnifiedVersionCreateRequest request,
        CancellationToken cancellationToken)
    {
        return database.ExecuteAsync(async (context, token) =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(token);
            var entity = ConfigurationUnifiedVersionMapper.ToEntity(CreateSummary(0, request));
            context.ConfigurationUnifiedVersions.Add(entity);
            await context.SaveChangesAsync(token);
            var version = entity.Version;
            context.ConfigurationUnifiedVersionDocuments.AddRange(request.Definitions.Select(definition =>
                ConfigurationUnifiedVersionMapper.ToEntity(version, definition)));
            await context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new ConfigurationUnifiedVersionSnapshot
            {
                Summary = ConfigurationUnifiedVersionMapper.ToSummary(entity),
                Definitions = request.Definitions.Select(definition => definition with { DefinitionKey = Key(definition.DefinitionKey) }).ToArray()
            };
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<ConfigurationUnifiedVersionSummary>> ListVersionsAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? definitionKey,
        int limit,
        CancellationToken cancellationToken)
    {
        return await database.ExecuteAsync(async (dbContext, token) =>
        {
            var query = dbContext.ConfigurationUnifiedVersions.AsNoTracking();
            if (from is not null)
            {
                var fromUtc = from.Value.UtcDateTime;
                query = query.Where(version => version.CreatedTime >= fromUtc);
            }

            if (to is not null)
            {
                var toUtc = to.Value.UtcDateTime;
                query = query.Where(version => version.CreatedTime <= toUtc);
            }

            if (!string.IsNullOrWhiteSpace(definitionKey))
            {
                var definitionIdentity = ConfigurationDefinitionKey.Normalize(definitionKey);
                query = query.Where(version => dbContext.ConfigurationUnifiedVersionDocuments.Any(document =>
                    document.Version == version.Version
                    && document.DefinitionKey == definitionIdentity));
            }

            var summaries = await query
                .OrderByDescending(version => version.Version)
                .Take(Math.Clamp(limit, 1, 500))
                .ToArrayAsync(token);
            return summaries.Select(ConfigurationUnifiedVersionMapper.ToSummary).ToArray();
        }, cancellationToken);
    }

    public Task<ConfigurationUnifiedVersionSnapshot?> GetVersionAsync(
        long version,
        CancellationToken cancellationToken)
    {
        return database.ExecuteAsync(
            (dbContext, token) => LoadSnapshotAsync(
                dbContext,
                dbContext.ConfigurationUnifiedVersions.Where(candidate => candidate.Version == version),
                token),
            cancellationToken);
    }

    public Task<ConfigurationUnifiedVersionSnapshot?> GetVersionByMutationGroupAsync(
        string mutationGroupId,
        CancellationToken cancellationToken)
    {
        return database.ExecuteAsync(
            (dbContext, token) => LoadSnapshotAsync(
                dbContext,
                dbContext.ConfigurationUnifiedVersions.Where(candidate =>
                    candidate.MutationGroupId == mutationGroupId),
                token),
            cancellationToken);
    }

    public async Task DeleteVersionAsync(long version, CancellationToken cancellationToken)
    {
        await database.ExecuteResilientAsync(async (context, token) =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            var summary = await context.ConfigurationUnifiedVersions.SingleOrDefaultAsync(entity => entity.Version == version, token)
                ?? throw new KeyNotFoundException($"Unified configuration version '{version}' was not found.");
            if (version == await context.ConfigurationUnifiedVersions.MaxAsync(entity => entity.Version, token))
                throw new InvalidOperationException("The latest unified configuration version cannot be deleted.");
            await context.ConfigurationUnifiedVersionDocuments.Where(document => document.Version == version).ExecuteDeleteAsync(token);
            context.ConfigurationUnifiedVersions.Remove(summary);
            await context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return true;
        }, cancellationToken);
    }

    private static ConfigurationUnifiedVersionSummary CreateSummary(
        long version,
        ConfigurationUnifiedVersionCreateRequest request)
    {
        return new ConfigurationUnifiedVersionSummary
        {
            Version = version,
            MutationGroupId = request.MutationGroupId,
            TriggerDefinitionKeys = ConfigurationUnifiedVersionMapper.NormalizeKeys(request.TriggerDefinitionKeys),
            DefinitionKeys = ConfigurationUnifiedVersionMapper.NormalizeKeys(
                request.Definitions.Select(static definition => definition.DefinitionKey)),
            DefinitionCount = request.Definitions.Count,
            CreatedTime = request.CreatedTime,
            ModifierId = request.ModifierId,
            ModifierName = request.ModifierName,
            Reason = request.Reason
        };
    }

    private static async Task<ConfigurationUnifiedVersionSnapshot?> LoadSnapshotAsync(
        ConfigurationDbContext dbContext,
        IQueryable<ConfigurationUnifiedVersionEntity> summaryQuery,
        CancellationToken cancellationToken)
    {
        var summaryEntity = await summaryQuery
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        if (summaryEntity is null)
        {
            return null;
        }

        var documents = await dbContext.ConfigurationUnifiedVersionDocuments
            .AsNoTracking()
            .Where(document => document.Version == summaryEntity.Version)
            .OrderBy(document => document.DisplayName)
            .ThenBy(document => document.DefinitionKey)
            .ToArrayAsync(cancellationToken);
        return new ConfigurationUnifiedVersionSnapshot
        {
            Summary = ConfigurationUnifiedVersionMapper.ToSummary(summaryEntity),
            Definitions = documents.Select(ConfigurationUnifiedVersionMapper.ToDefinitionSnapshot).ToArray()
        };
    }
}
