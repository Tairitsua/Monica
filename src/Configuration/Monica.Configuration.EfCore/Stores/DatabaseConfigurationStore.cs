using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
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
                            DateTime.UtcNow, null, null);
                        context.ConfigurationEffectiveValues.Add(entity);
                        existing[key] = entity;
                    }
                    await context.SaveChangesAsync(token);
                    return seeds.Select(seed => ConfigurationEffectiveValueMapper.ToDocument(existing[Key(seed.Definition.DefinitionKey)])).ToArray();
                }, ct);
            }
            catch (DbUpdateException exception) when (attempt < 4 && (ConfigurationDatabaseExceptionClassifier.IsWriteConflict(exception) || ConfigurationDatabaseExceptionClassifier.CanRetryTransaction(exception)))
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

    public async Task<IReadOnlyDictionary<string, long>> GetVersionsAsync(CancellationToken cancellationToken) =>
        await database.ExecuteAsync((context, token) => context.ConfigurationEffectiveValues.AsNoTracking()
            .ToDictionaryAsync(row => row.DefinitionKey, row => row.Version, token), cancellationToken);

    public Task PurgeDefinitionAsync(ConfigurationDefinitionPurgeRequest request, CancellationToken cancellationToken) =>
        database.ExecuteAsync(async (context, token) =>
        {
            var key = Key(request.DefinitionKey);
            var count = await context.ConfigurationEffectiveValues
                .Where(row => row.DefinitionKey == key && row.Version == request.ExpectedVersion)
                .ExecuteDeleteAsync(token);
            if (count != 1) throw new ConfigurationConcurrencyConflictException($"Configuration '{key}' changed during review.");
        }, cancellationToken);

    public async Task<ConfigurationMutationBatchCommitResult> CommitAsync(ConfigurationMutationBatchCommitRequest request,
        CancellationToken ct)
    {
        try
        {
            return await WriteTransactionAsync(request.Snapshot is not null || request.ExpectedVersions.Count != 0, async (context, token) =>
            {
                var keys = request.Items.Select(item => Key(item.SaveRequest.Definition.DefinitionKey))
                    .Union(request.ExpectedVersions.Keys.Select(Key)).ToArray();
                var existing = await context.ConfigurationEffectiveValues.Where(entity => keys.Contains(entity.DefinitionKey))
                    .ToDictionaryAsync(entity => entity.DefinitionKey, token);
                foreach (var (key, version) in request.ExpectedVersions)
                    if ((existing.GetValueOrDefault(Key(key))?.Version ?? 0) != version)
                        throw new ConfigurationConcurrencyConflictException($"Configuration '{key}' changed during review.");

                var documents = new Dictionary<string, ConfigurationEffectiveValueDocument?>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in request.Items)
                {
                    var key = Key(item.SaveRequest.Definition.DefinitionKey);
                    var saved = Save(context, item.SaveRequest, existing.GetValueOrDefault(key));
                    documents.Add(key, ConfigurationEffectiveValueMapper.ToDocument(saved));
                    context.ConfigurationValueHistories.AddRange(item.Histories.Select(history =>
                        ConfigurationHistoryMapper.ToEntity(history with
                        {
                            Version = saved.Version, MutationGroupId = request.MutationGroup.GroupId
                        })));
                }
                if (documents.Count > 0)
                {
                    context.ConfigurationMutationGroups.Add(ConfigurationHistoryMapper.ToEntity(request.MutationGroup));
                    await context.SaveChangesAsync(token);
                    if (request.Snapshot is not null)
                        await CaptureStoreSnapshotAsync(context, request.Snapshot, token);
                }
                return new ConfigurationMutationBatchCommitResult { MutationGroup = request.MutationGroup, Documents = documents };
            }, ct);
        }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException ||
            exception is DbUpdateException update && update.Entries.Any(entry => entry.Entity is ConfigurationEffectiveValueEntity)
            && ConfigurationDatabaseExceptionClassifier.IsWriteConflict(update))
        {
            throw new ConfigurationConcurrencyConflictException("A configuration document changed while committing its mutation group.", exception);
        }
    }

    private async Task<T> WriteTransactionAsync<T>(bool protectScope,
        Func<ConfigurationDbContext, CancellationToken, Task<T>> write, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await database.ExecuteResilientAsync(async (context, token) =>
                {
                    var provider = context.Database.ProviderName ?? "";
                    var useTableLock = protectScope && (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
                        || provider.Contains("GaussDB", StringComparison.OrdinalIgnoreCase));
                    await using var transaction = protectScope && !useTableLock
                        ? await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token)
                        : await context.Database.BeginTransactionAsync(token);
                    if (useTableLock)
                    {
                        // Fence all value writers before reading the scope, including inserts of missing rows.
                        // Ordinary readers remain concurrent. The table name comes exclusively from the EF model.
                        var entity = context.Model.FindEntityType(typeof(ConfigurationEffectiveValueEntity))!;
                        var sql = context.GetService<Microsoft.EntityFrameworkCore.Storage.ISqlGenerationHelper>();
                        var table = sql.DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());
                        var command = $"LOCK TABLE {table} IN SHARE ROW EXCLUSIVE MODE";
                        await context.Database.ExecuteSqlRawAsync(command, token);
                    }
                    var result = await write(context, token);
                    await transaction.CommitAsync(token);
                    return result;
                }, ct);
            }
            catch (Exception failure) when (attempt < 3 && ConfigurationDatabaseExceptionClassifier.CanRetryTransaction(failure))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20 << attempt), ct);
            }
        }
    }

    private static ConfigurationEffectiveValueEntity Save(ConfigurationDbContext context, ConfigurationEffectiveValueSaveRequest request,
        ConfigurationEffectiveValueEntity? existing)
    {
        var key = Key(request.Definition.DefinitionKey);
        if (request.Definition.Kind != ConfigurationKind.Managed) throw new InvalidOperationException("Startup configuration cannot be persisted.");
        var version = existing?.Version ?? 0;
        if (request.ExpectedVersion != version)
            throw new ConfigurationConcurrencyConflictException($"Expected version {request.ExpectedVersion} for '{key}', but current version is {version}.");
        if (existing is null)
        {
            existing = ConfigurationEffectiveValueEntity.Create(key);
            context.ConfigurationEffectiveValues.Add(existing);
        }
        existing.Apply(request.Json is null ? null : ConfigurationPersistenceValueConverter.NormalizeJson(request.Json),
            DateTime.UtcNow, request.Context.ModifierId, request.Context.ModifierName);
        return existing;
    }

    private static string Key(string key) => ConfigurationDefinitionKey.Normalize(key);
}
