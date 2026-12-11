using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monica.Configuration.EfCore.DbContext;
using Monica.Configuration.EfCore.Entities;
using Monica.Configuration.EfCore.Stores.Support;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;

namespace Monica.Configuration.EfCore.Stores;

internal sealed partial class DatabaseConfigurationStore
{
    public async Task PublishAsync(ConfigurationDefinitionPublicationBatch batch, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await database.ExecuteResilientAsync(async (context, token) =>
                {
                    await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                    await PublishAsync(context, batch, token);
                    await context.SaveChangesAsync(token);
                    await transaction.CommitAsync(token);
                    return true;
                }, ct);
                return;
            }
            catch (Exception exception) when (attempt < 4 && ConfigurationDatabaseExceptionClassifier.IsWriteConflict(exception))
            {
                await Task.Delay(25 * (attempt + 1), ct);
            }
        }
    }

    private static async Task PublishAsync(ConfigurationDbContext context, ConfigurationDefinitionPublicationBatch batch, CancellationToken ct)
    {
        var publisherKey = batch.Publisher.PublisherKey.ToUpperInvariant();
        var incoming = batch.Publications.ToDictionary(publication => Key(publication.Definition.DefinitionKey));
        var excluded = batch.ExcludedDefinitionKeys.Select(Key).ToArray();
        var previousKeys = await context.ConfigurationDefinitionPublishers.Where(state => state.PublisherKey == publisherKey
            && !excluded.Contains(state.DefinitionKey)).Select(state => state.DefinitionKey).ToArrayAsync(ct);
        var keys = previousKeys.Concat(incoming.Keys).Distinct().ToArray();
        if (keys.Length == 0) return;
        var definitions = await context.ConfigurationDefinitions.Where(entity => keys.Contains(entity.DefinitionKey))
            .ToDictionaryAsync(entity => entity.DefinitionKey, ct);
        var observations = await context.ConfigurationDefinitionPublishers.Where(entity => keys.Contains(entity.DefinitionKey)).ToArrayAsync(ct);
        var byDefinition = observations.ToLookup(entity => entity.DefinitionKey);
        foreach (var key in keys)
        {
            incoming.TryGetValue(key, out var publication);
            definitions.TryGetValue(key, out var entity);
            if (publication is null && entity is null) continue;
            var states = byDefinition[key].ToList();
            var previousStates = states.Select(ToPublisherState).ToArray();
            var own = states.SingleOrDefault(state => state.PublisherKey == publisherKey);
            if (publication is null)
            {
                if (own is not null)
                {
                    context.ConfigurationDefinitionPublishers.Remove(own);
                    states.Remove(own);
                }
            }
            else
            {
                if (own is null)
                {
                    own = new() { DefinitionKey = key, PublisherKey = publisherKey };
                    states.Add(own);
                    context.ConfigurationDefinitionPublishers.Add(own);
                }
                own.ObservationKind = publication.ReloadBehaviorObservation.Kind.ToString();
                own.ReloadBehavior = publication.ReloadBehaviorObservation.Behavior.ToString();
                own.PublisherVersion = batch.Publisher.Version;
            }
            var currentStates = states.Select(ToPublisherState).ToArray();
            var behavior = ConfigurationReloadBehaviorObservation.Aggregate(currentStates
                .Select(state => new ConfigurationReloadBehaviorObservation(state.ObservationKind, state.ReloadBehavior)));
            var previous = entity is null ? null : ToRecord(entity, previousStates.Length > 0);
            if (entity is null)
            {
                entity = new ConfigurationDefinitionEntity { DefinitionKey = key };
                context.ConfigurationDefinitions.Add(entity);
            }
            if (publication is { Definition: var definition })
            {
                entity.SectionPath = definition.SectionPath;
                entity.DisplayName = definition.DisplayName;
                entity.Description = definition.Description;
                entity.ClrTypeName = ConfigurationDefinitionSchemaCodec.ToCompactClrTypeName(definition.ClrTypeName);
                entity.FromProject = definition.FromProject;
                entity.Category = definition.Category;
                entity.SchemaHash = definition.SchemaHash;
                entity.SchemaJson = ConfigurationDefinitionSchemaCodec.SerializeSchema(definition);
            }
            entity.ReloadBehavior = behavior.ToString();
            var current = ToRecord(entity, currentStates.Length > 0);
            if (previous is not null && current with { LifecycleState = previous.LifecycleState } == previous) continue;

            var schemaChanged = previous is not null && previous.SchemaHash != entity.SchemaHash;
            entity.SchemaVersion = previous is null ? Math.Max(1, publication!.Definition.SchemaVersion)
                : schemaChanged ? Math.Max(previous.SchemaVersion, publication?.Definition.SchemaVersion ?? 0) + 1 : previous.SchemaVersion;
            entity.DefinitionRevision = (previous?.DefinitionRevision ?? 0) + 1;
            context.ConfigurationDefinitionPublishHistories.Add(CreateHistory(entity, previous, batch.Publisher, previousStates, currentStates));
        }
    }

    public Task RetirePublisherAsync(ConfigurationPublisherIdentity publisher, CancellationToken ct) =>
        PublishAsync(ConfigurationDefinitionPublicationBatch.Create(publisher, []), ct);

    private static ConfigurationDefinitionPublishHistoryEntity CreateHistory(ConfigurationDefinitionEntity entity,
        ConfigurationPublishedDefinitionRecord? previous, ConfigurationPublisherIdentity publisher,
        IReadOnlyList<ConfigurationDefinitionPublisherState> previousStates, IReadOnlyList<ConfigurationDefinitionPublisherState> currentStates)
    {
        var kind = previous is null ? ConfigurationDefinitionPublishChangeKind.Created
            : previous.SchemaHash != entity.SchemaHash ? ConfigurationDefinitionPublishChangeKind.SchemaChanged : ConfigurationDefinitionPublishChangeKind.MetadataChanged;
        var changes = new List<object>();
        void Add(string field, string? before, string? after)
        {
            if (before != after) changes.Add(new { Field = field, PreviousValue = before, NewValue = after });
        }
        Add(nameof(entity.SectionPath), previous?.SectionPath, entity.SectionPath);
        Add(nameof(entity.DisplayName), previous?.DisplayName, entity.DisplayName);
        Add(nameof(entity.Description), previous?.Description, entity.Description);
        Add(nameof(entity.ClrTypeName), previous?.ClrTypeName, entity.ClrTypeName);
        Add(nameof(entity.FromProject), previous?.FromProject, entity.FromProject);
        Add(nameof(entity.Category), previous?.Category, entity.Category);
        Add(nameof(entity.ReloadBehavior), previous?.ReloadBehavior, entity.ReloadBehavior);
        Add(nameof(entity.SchemaHash), previous?.SchemaHash, entity.SchemaHash);
        Add("PublisherStates", JsonSerializer.Serialize(previousStates.OrderBy(state => state.PublisherKey)),
            JsonSerializer.Serialize(currentStates.OrderBy(state => state.PublisherKey)));
        return new()
        {
            HistoryId = Guid.CreateVersion7().ToString("D"), DefinitionKey = entity.DefinitionKey, SectionPath = entity.SectionPath,
            DisplayName = entity.DisplayName, Description = entity.Description, FromProject = entity.FromProject, Category = entity.Category,
            ChangeKind = kind.ToString(), DefinitionRevision = entity.DefinitionRevision,
            PreviousSchemaVersion = previous?.SchemaVersion, NewSchemaVersion = entity.SchemaVersion,
            PreviousSchemaHash = previous?.SchemaHash, NewSchemaHash = entity.SchemaHash,
            PreviousSchemaJson = previous?.SchemaJson, NewSchemaJson = entity.SchemaJson,
            ChangeSummaryJson = JsonSerializer.Serialize(new { ChangeKind = kind.ToString(), Changes = changes }),
            PublisherId = publisher.InstanceId, PublisherName = publisher.Name, PublisherVersion = publisher.Version, PublishedTime = DateTime.UtcNow
        };
    }

    private static ConfigurationPublishedDefinitionRecord ToRecord(ConfigurationDefinitionEntity entity, bool active) => new()
    {
        StoreKey = ConfigurationDatabase.Descriptor.StoreKey, DefinitionKey = entity.DefinitionKey, SectionPath = entity.SectionPath,
        DisplayName = entity.DisplayName, Description = entity.Description, ClrTypeName = entity.ClrTypeName, FromProject = entity.FromProject,
        Category = entity.Category, SchemaVersion = entity.SchemaVersion, DefinitionRevision = entity.DefinitionRevision,
        SchemaHash = entity.SchemaHash, ReloadBehavior = entity.ReloadBehavior, SchemaJson = entity.SchemaJson,
        LifecycleState = active ? ConfigurationDefinitionLifecycleState.Active : ConfigurationDefinitionLifecycleState.Retired
    };

    private static ConfigurationDefinitionPublisherState ToPublisherState(ConfigurationDefinitionPublisherStateEntity state) => new()
    {
        PublisherKey = state.PublisherKey, PublisherVersion = state.PublisherVersion,
        ObservationKind = Enum.Parse<ConfigurationReloadBehaviorObservationKind>(state.ObservationKind),
        ReloadBehavior = Enum.Parse<ConfigurationReloadBehavior>(state.ReloadBehavior)
    };

    public async Task<IReadOnlyList<ConfigurationPublishedDefinitionEntry>> ListPublishedDefinitionEntriesAsync(CancellationToken ct) =>
        await database.ExecuteAsync(async (context, token) =>
        {
            var active = (await context.ConfigurationDefinitionPublishers.AsNoTracking().Select(state => state.DefinitionKey).Distinct().ToArrayAsync(token)).ToHashSet();
            var entities = await context.ConfigurationDefinitions.AsNoTracking().OrderBy(entity => entity.DisplayName).ThenBy(entity => entity.DefinitionKey).ToArrayAsync(token);
            return entities.Select(entity => ConfigurationPublishedDefinitionEntry.Materialize(ToRecord(entity, active.Contains(entity.DefinitionKey)))).ToArray();
        }, ct);

    public Task<ConfigurationPublishedDefinitionEntry?> GetPublishedDefinitionEntryAsync(string definitionKey, CancellationToken ct) =>
        database.ExecuteAsync(async (context, token) =>
        {
            var key = Key(definitionKey);
            var entity = await context.ConfigurationDefinitions.AsNoTracking().SingleOrDefaultAsync(entity => entity.DefinitionKey == key, token);
            if (entity is null) return null;
            var active = await context.ConfigurationDefinitionPublishers.AnyAsync(state => state.DefinitionKey == key, token);
            return ConfigurationPublishedDefinitionEntry.Materialize(ToRecord(entity, active));
        }, ct);

    public Task<ConfigurationDefinitionPublicationOverview> GetDefinitionPublicationOverviewAsync(string definitionKey, int limit, CancellationToken ct) =>
        database.ExecuteAsync(async (context, token) =>
        {
            var key = Key(definitionKey);
            var entity = await context.ConfigurationDefinitions.AsNoTracking().SingleOrDefaultAsync(entity => entity.DefinitionKey == key, token)
                ?? throw new KeyNotFoundException($"Definition '{definitionKey}' was not found.");
            var states = await context.ConfigurationDefinitionPublishers.AsNoTracking().Where(state => state.DefinitionKey == key)
                .OrderBy(state => state.PublisherKey).ToArrayAsync(token);
            var histories = await context.ConfigurationDefinitionPublishHistories.AsNoTracking().Where(history => history.DefinitionKey == key)
                .OrderByDescending(history => history.DefinitionRevision).Take(Math.Clamp(limit, 1, 200)).ToArrayAsync(token);
            return new ConfigurationDefinitionPublicationOverview
            {
                DefinitionKey = key, DefinitionRevision = entity.DefinitionRevision, SchemaVersion = entity.SchemaVersion,
                LifecycleState = states.Length == 0 ? ConfigurationDefinitionLifecycleState.Retired : ConfigurationDefinitionLifecycleState.Active,
                ReloadBehavior = Enum.Parse<ConfigurationReloadBehavior>(entity.ReloadBehavior),
                PublisherStates = states.Select(ToPublisherState).ToArray(), RevisionHistories = histories.Select(ConfigurationHistoryMapper.ToPublishHistory).ToArray()
            };
        }, ct);

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<ConfigurationDefinitionPublisherState>>> GetDefinitionPublisherStatesAsync(
        IReadOnlyCollection<string> definitionKeys, CancellationToken ct)
    {
        var keys = definitionKeys.Select(Key).Distinct().ToArray();
        if (keys.Length == 0) return new Dictionary<string, IReadOnlyList<ConfigurationDefinitionPublisherState>>(StringComparer.OrdinalIgnoreCase);
        return await database.ExecuteAsync(async (context, token) =>
        {
            var states = await context.ConfigurationDefinitionPublishers.AsNoTracking().Where(state => keys.Contains(state.DefinitionKey))
                .OrderBy(state => state.PublisherKey).ToArrayAsync(token);
            var lookup = states.ToLookup(state => state.DefinitionKey);
            return keys.ToDictionary(key => key, key => (IReadOnlyList<ConfigurationDefinitionPublisherState>)lookup[key].Select(ToPublisherState).ToArray(),
                StringComparer.OrdinalIgnoreCase);
        }, ct);
    }

    public Task<ConfigurationDefinitionPurgePreview> PreviewDefinitionPurgeAsync(string definitionKey, CancellationToken ct) =>
        database.ExecuteAsync(async (context, token) =>
        {
            var key = Key(definitionKey);
            var entity = await context.ConfigurationDefinitions.AsNoTracking().SingleOrDefaultAsync(entity => entity.DefinitionKey == key, token)
                ?? throw new KeyNotFoundException($"Definition '{definitionKey}' was not found.");
            var publishers = await context.ConfigurationDefinitionPublishers.Where(state => state.DefinitionKey == key).Select(state => state.PublisherKey).ToArrayAsync(token);
            var version = await context.ConfigurationEffectiveValues.Where(value => value.DefinitionKey == key).Select(value => (long?)value.Version).SingleOrDefaultAsync(token);
            var histories = context.ConfigurationValueHistories.Where(history => history.DefinitionKey == key);
            return new ConfigurationDefinitionPurgePreview
            {
                DefinitionKey = key, DisplayName = entity.DisplayName, DefinitionRevision = entity.DefinitionRevision,
                LifecycleState = publishers.Length == 0 ? ConfigurationDefinitionLifecycleState.Retired : ConfigurationDefinitionLifecycleState.Active,
                ActivePublisherKeys = publishers, HasEffectiveValue = version is not null, EffectiveValueVersion = version,
                PublicationHistoryCount = await context.ConfigurationDefinitionPublishHistories.CountAsync(history => history.DefinitionKey == key, token),
                RetainedValueHistoryCount = await histories.CountAsync(token),
                RetainedMutationGroupCount = await histories.Where(history => history.MutationGroupId != null).Select(history => history.MutationGroupId).Distinct().CountAsync(token),
                RetainedUnifiedVersionCount = await context.ConfigurationUnifiedVersionDocuments.CountAsync(document => document.DefinitionKey == key, token)
            };
        }, ct);

    public async Task PurgeDefinitionAsync(ConfigurationDefinitionPurgeRequest request, CancellationToken ct)
    {
        try
        {
            await database.ExecuteResilientAsync(async (context, token) =>
            {
                await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                var key = Key(request.DefinitionKey);
                var entity = await context.ConfigurationDefinitions.SingleOrDefaultAsync(entity => entity.DefinitionKey == key, token)
                    ?? throw new KeyNotFoundException($"Definition '{request.DefinitionKey}' was not found.");
                if (await context.ConfigurationDefinitionPublishers.AnyAsync(state => state.DefinitionKey == key, token))
                    throw new ConfigurationConcurrencyConflictException($"Definition '{key}' is active and cannot be purged.");
                if (request.ExpectedDefinitionRevision != entity.DefinitionRevision)
                    throw new ConfigurationConcurrencyConflictException($"Expected definition revision {request.ExpectedDefinitionRevision}, but current revision is {entity.DefinitionRevision}.");
                context.ConfigurationDefinitions.Remove(entity);
                var value = await context.ConfigurationEffectiveValues.SingleOrDefaultAsync(entity => entity.DefinitionKey == key, token);
                if (value is not null) context.ConfigurationEffectiveValues.Remove(value);
                await context.ConfigurationDefinitionPublishHistories.Where(history => history.DefinitionKey == key).ExecuteDeleteAsync(token);
                await context.SaveChangesAsync(token);
                await transaction.CommitAsync(token);
                return true;
            }, ct);
        }
        catch (Exception exception) when (ConfigurationDatabaseExceptionClassifier.IsWriteConflict(exception))
        {
            throw new ConfigurationConcurrencyConflictException("The configuration definition changed during purge.", exception);
        }
    }
}
