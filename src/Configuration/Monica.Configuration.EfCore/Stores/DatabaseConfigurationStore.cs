using Microsoft.EntityFrameworkCore;
using Monica.Configuration.Abstractions;
using Monica.Configuration.EfCore.DbContext;
using Monica.Configuration.EfCore.Entities;
using Monica.Configuration.EfCore.Stores.Support;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;

namespace Monica.Configuration.EfCore.Stores;

internal sealed partial class DatabaseConfigurationStore(ConfigurationDatabase database) : IConfigurationStore, IConfigurationSnapshotStore
{
    public ConfigurationStoreDescriptor Descriptor => ConfigurationDatabase.Descriptor;

    public async Task<ConfigurationEffectiveValueDocument> EnsureCreatedAsync(ConfigurationDefinition definition,
        string seedJson, CancellationToken ct) => (await EnsureCreatedAsync([new ConfigurationEffectiveValueSeed(definition, seedJson)], ct))[0];

    public async Task<IReadOnlyList<ConfigurationEffectiveValueDocument>> EnsureCreatedAsync(IReadOnlyList<ConfigurationEffectiveValueSeed> seeds,
        CancellationToken ct)
    {
        if (seeds.Count == 0) return [];
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await database.ExecuteAsync(async (context, token) =>
                {
                    var keys = seeds.Select(seed => Key(seed.Definition.DefinitionKey)).Distinct().ToArray();
                    var existing = await context.ConfigurationEffectiveValues.Where(entity => keys.Contains(entity.DefinitionKey))
                        .ToDictionaryAsync(entity => entity.DefinitionKey, token);
                    foreach (var seed in seeds)
                    {
                        var key = Key(seed.Definition.DefinitionKey);
                        if (existing.ContainsKey(key)) continue;
                        var entity = ConfigurationEffectiveValueEntity.Create(key);
                        entity.Apply(ConfigurationPersistenceValueConverter.NormalizeJson(seed.MaterializeSeedJson()),
                            seed.Definition.SchemaVersion, DateTime.UtcNow, null, null);
                        context.ConfigurationEffectiveValues.Add(entity);
                        existing[key] = entity;
                    }
                    await context.SaveChangesAsync(token);
                    return seeds.Select(seed => ConfigurationEffectiveValueMapper.ToDocument(existing[Key(seed.Definition.DefinitionKey)])).ToArray();
                }, ct);
            }
            catch (DbUpdateException exception) when (attempt < 4 && ConfigurationDatabaseExceptionClassifier.IsWriteConflict(exception))
            {
                await Task.Delay(25 * (attempt + 1), ct);
            }
        }
    }

    public Task<ConfigurationEffectiveValueDocument?> GetAsync(string definitionKey, CancellationToken ct) =>
        database.ExecuteAsync(async (context, token) =>
        {
            var key = Key(definitionKey);
            var entity = await context.ConfigurationEffectiveValues.AsNoTracking().SingleOrDefaultAsync(entity => entity.DefinitionKey == key, token);
            return entity is null ? null : ConfigurationEffectiveValueMapper.ToDocument(entity);
        }, ct);

    public async Task<IReadOnlyList<ConfigurationEffectiveValueDocument?>> GetManyAsync(IReadOnlyList<string> definitionKeys, CancellationToken ct)
    {
        if (definitionKeys.Count == 0) return [];
        return await database.ExecuteAsync(async (context, token) =>
        {
            var keys = definitionKeys.Select(Key).ToArray();
            var documents = await context.ConfigurationEffectiveValues.AsNoTracking().Where(entity => keys.Contains(entity.DefinitionKey))
                .ToDictionaryAsync(entity => entity.DefinitionKey, token);
            return keys.Select(key => documents.TryGetValue(key, out var entity) ? ConfigurationEffectiveValueMapper.ToDocument(entity) : null).ToArray();
        }, ct);
    }

    public async Task<ConfigurationEffectiveValueDocument?> SaveAsync(ConfigurationEffectiveValueSaveRequest request, CancellationToken ct)
    {
        try
        {
            return await database.ExecuteAsync(async (context, token) =>
            {
                var key = Key(request.Definition.DefinitionKey);
                var existing = await context.ConfigurationEffectiveValues.SingleOrDefaultAsync(entity => entity.DefinitionKey == key, token);
                var saved = Save(context, request, existing);
                await context.SaveChangesAsync(token);
                return saved is null ? null : ConfigurationEffectiveValueMapper.ToDocument(saved);
            }, ct);
        }
        catch (Exception exception) when (ConfigurationDatabaseExceptionClassifier.IsWriteConflict(exception))
        {
            throw new ConfigurationConcurrencyConflictException("The configuration document changed during the write.", exception);
        }
    }

    public Task<ConfigurationMutationBatchCommitResult> CommitAsync(ConfigurationMutationBatchCommitRequest request, CancellationToken ct) =>
        CommitCoreAsync(request, null, ct);

    public Task<ConfigurationMutationBatchCommitResult> CommitWithSnapshotAsync(ConfigurationMutationBatchCommitRequest request,
        ConfigurationSnapshotWrite snapshot, CancellationToken cancellationToken) =>
        CommitCoreAsync(request, snapshot, cancellationToken);

    private async Task<ConfigurationMutationBatchCommitResult> CommitCoreAsync(ConfigurationMutationBatchCommitRequest request,
        ConfigurationSnapshotWrite? snapshot, CancellationToken ct)
    {
        try
        {
            return await database.ExecuteResilientAsync(async (context, token) =>
            {
                await using var transaction = snapshot is null
                    ? await context.Database.BeginTransactionAsync(token)
                    : await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
                var keys = request.Items.Select(item => Key(item.SaveRequest.Definition.DefinitionKey)).ToArray();
                var existing = await context.ConfigurationEffectiveValues.Where(entity => keys.Contains(entity.DefinitionKey))
                    .ToDictionaryAsync(entity => entity.DefinitionKey, token);
                var documents = new Dictionary<string, ConfigurationEffectiveValueDocument?>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in request.Items)
                {
                    var key = Key(item.SaveRequest.Definition.DefinitionKey);
                    var previous = existing.GetValueOrDefault(key);
                    var oldVersion = previous?.Version ?? 0;
                    var saved = Save(context, item.SaveRequest, previous);
                    documents[key] = saved is null ? null : ConfigurationEffectiveValueMapper.ToDocument(saved);
                    context.ConfigurationValueHistories.AddRange(item.Histories.Select(history => ConfigurationHistoryMapper.ToEntity(history with
                    {
                        Version = saved?.Version ?? oldVersion + 1
                    })));
                }
                context.ConfigurationValueHistories.AddRange(request.Histories.Select(ConfigurationHistoryMapper.ToEntity));
                var group = await context.ConfigurationMutationGroups.SingleOrDefaultAsync(entity => entity.GroupId == request.MutationGroup.GroupId, token);
                if (group is null) context.ConfigurationMutationGroups.Add(ConfigurationHistoryMapper.ToEntity(request.MutationGroup));
                else ConfigurationHistoryMapper.ApplyTo(request.MutationGroup, group);
                await context.SaveChangesAsync(token);
                if (snapshot is not null)
                    await CaptureStoreSnapshotAsync(context, snapshot, token);
                await transaction.CommitAsync(token);
                return new ConfigurationMutationBatchCommitResult { MutationGroup = request.MutationGroup, Documents = documents };
            }, ct);
        }
        catch (Exception exception) when (ConfigurationDatabaseExceptionClassifier.IsWriteConflict(exception))
        {
            throw new ConfigurationConcurrencyConflictException("A configuration document changed while committing its mutation group.", exception);
        }
    }

    private static ConfigurationEffectiveValueEntity? Save(ConfigurationDbContext context, ConfigurationEffectiveValueSaveRequest request,
        ConfigurationEffectiveValueEntity? existing)
    {
        var key = Key(request.Definition.DefinitionKey);
        if (request.Definition.Kind != ConfigurationKind.Managed) throw new InvalidOperationException("Startup configuration cannot be persisted.");
        var version = existing?.Version ?? 0;
        if (request.ExpectedVersion is { } expected && expected != version)
            throw new ConfigurationConcurrencyConflictException($"Expected version {expected} for '{key}', but current version is {version}.");
        if (request.Json is null)
        {
            if (existing is not null) context.ConfigurationEffectiveValues.Remove(existing);
            return null;
        }
        if (existing is null)
        {
            existing = ConfigurationEffectiveValueEntity.Create(key);
            context.ConfigurationEffectiveValues.Add(existing);
        }
        existing.Apply(ConfigurationPersistenceValueConverter.NormalizeJson(request.Json), request.Definition.SchemaVersion,
            DateTime.UtcNow, request.Context.ModifierId, request.Context.ModifierName);
        return existing;
    }

    private static string Key(string key) => ConfigurationDefinitionKey.Normalize(key);
}
