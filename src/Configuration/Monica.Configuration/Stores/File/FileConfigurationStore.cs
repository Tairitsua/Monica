using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using IoFile = System.IO.File;

namespace Monica.Configuration.Stores.File;

/// <summary>Persists a lightweight configuration store as one atomically replaced JSON document.</summary>
/// <remarks>All store writers coordinate through a cross-process directory lease. Reads observe a complete committed state.</remarks>
internal sealed class FileConfigurationStore(IOptions<ConfigurationFileStoreOptions> options) : IConfigurationStore, IConfigurationSnapshotStore
{
    private readonly string _directory = Path.GetFullPath(options.Value.RootDirectory);
    private static readonly JsonSerializerOptions JSON_OPTIONS = new(ConfigurationPersistedJsonOptions.CompactValue)
    {
        Converters = { new LogicalPathConverter() }
    };

    public ConfigurationStoreDescriptor Descriptor { get; } = new()
    {
        StoreKey = "file:default", DisplayName = "File", Kind = ConfigurationStoreKind.File,
        SupportsEffectiveValues = true, SupportsHistory = true, SupportsMetadata = true
    };

    private string StorePath => Path.Combine(_directory, "store.json");

    private async Task<StoreData> ReadAsync(CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(StorePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return await JsonSerializer.DeserializeAsync<StoreData>(stream, JSON_OPTIONS, ct)
                ?? throw new InvalidDataException("Configuration store contains no state.");
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    private async Task<T> WriteAsync<T>(Func<StoreData, T> change, CancellationToken ct)
    {
        await using var lease = await ConfigurationFileWriteLease.AcquireAsync(_directory, ct);
        var data = await ReadAsync(ct);
        var result = change(data);
        await ConfigurationFileWriteLease.ReplaceAsync(StorePath, JsonSerializer.SerializeToUtf8Bytes(data, JSON_OPTIONS), ct);
        return result;
    }

    public async Task<ConfigurationEffectiveValueDocument?> GetAsync(string definitionKey, CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Values.GetValueOrDefault(Key(definitionKey));

    public async Task<IReadOnlyList<ConfigurationEffectiveValueDocument?>> GetManyAsync(
        IReadOnlyList<string> definitionKeys, CancellationToken cancellationToken)
    {
        var data = await ReadAsync(cancellationToken);
        return definitionKeys.Select(key => data.Values.GetValueOrDefault(Key(key))).ToArray();
    }

    public async Task<ConfigurationEffectiveValueDocument> EnsureCreatedAsync(ConfigurationDefinition definition,
        string seedJson, CancellationToken cancellationToken) =>
        (await EnsureCreatedAsync([new ConfigurationEffectiveValueSeed(definition, seedJson)], cancellationToken))[0];

    public async Task<IReadOnlyList<ConfigurationEffectiveValueDocument>> EnsureCreatedAsync(
        IReadOnlyList<ConfigurationEffectiveValueSeed> seeds, CancellationToken cancellationToken)
    {
        if (seeds.Count == 0) return [];
        var existing = await GetManyAsync(seeds.Select(seed => seed.Definition.DefinitionKey).ToArray(), cancellationToken);
        if (existing.All(document => document is not null)) return existing.Select(document => document!).ToArray();
        return await WriteAsync(data => seeds.Select(seed =>
        {
            var key = Key(seed.Definition.DefinitionKey);
            if (data.Values.TryGetValue(key, out var document)) return document;
            return Save(data, new() { Definition = seed.Definition, Json = seed.MaterializeSeedJson(), ExpectedVersion = 0 })!;
        }).ToArray(), cancellationToken);
    }

    public Task<ConfigurationEffectiveValueDocument?> SaveAsync(ConfigurationEffectiveValueSaveRequest request,
        CancellationToken cancellationToken) => WriteAsync(data => Save(data, request), cancellationToken);

    private static ConfigurationEffectiveValueDocument? Save(StoreData data, ConfigurationEffectiveValueSaveRequest request)
    {
        var key = Key(request.Definition.DefinitionKey);
        if (request.Definition.Kind != ConfigurationKind.Managed)
            throw new InvalidOperationException("Startup configuration cannot be persisted.");
        var previous = data.Values.GetValueOrDefault(key);
        var version = previous?.Version ?? 0;
        if (request.ExpectedVersion is { } expected && expected != version)
            throw new ConfigurationConcurrencyConflictException($"Expected version {expected} for '{key}', but current version is {version}.");
        if (request.Json is null)
        {
            data.Values.Remove(key);
            return null;
        }
        using var document = JsonDocument.Parse(request.Json);
        var saved = new ConfigurationEffectiveValueDocument
        {
            DefinitionKey = key, Json = document.RootElement.GetRawText(), Version = version + 1,
            SchemaVersion = request.Definition.SchemaVersion, LastModifiedTime = DateTimeOffset.UtcNow,
            LastModifierId = request.Context.ModifierId, LastModifierName = request.Context.ModifierName
        };
        data.Values[key] = saved;
        return saved;
    }

    public Task<ConfigurationMutationBatchCommitResult> CommitAsync(ConfigurationMutationBatchCommitRequest request,
        CancellationToken cancellationToken) => WriteAsync(data => Commit(data, request), cancellationToken);

    public Task<ConfigurationMutationBatchCommitResult> CommitWithSnapshotAsync(ConfigurationMutationBatchCommitRequest request,
        ConfigurationSnapshotWrite snapshot, CancellationToken cancellationToken) => WriteAsync(data =>
    {
        var result = Commit(data, request);
        CaptureStoreSnapshot(data, snapshot);
        return result;
    }, cancellationToken);

    private static ConfigurationMutationBatchCommitResult Commit(StoreData data, ConfigurationMutationBatchCommitRequest request)
    {
        var documents = new Dictionary<string, ConfigurationEffectiveValueDocument?>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in request.Items)
        {
            var key = Key(item.SaveRequest.Definition.DefinitionKey);
            var previousVersion = data.Values.GetValueOrDefault(key)?.Version ?? 0;
            var saved = Save(data, item.SaveRequest);
            documents[key] = saved;
            data.Histories.AddRange(item.Histories.Select(history => history with
            {
                DefinitionKey = key, Version = saved?.Version ?? previousVersion + 1
            }));
        }
        data.Histories.AddRange(request.Histories.Select(NormalizeHistory));
        data.Groups[request.MutationGroup.GroupId] = request.MutationGroup;
        return new ConfigurationMutationBatchCommitResult { MutationGroup = request.MutationGroup, Documents = documents };
    }

    public Task AppendHistoryAsync(ConfigurationValueHistory history, CancellationToken cancellationToken) =>
        WriteAsync(data => { data.Histories.Add(NormalizeHistory(history)); return true; }, cancellationToken);

    private static ConfigurationValueHistory NormalizeHistory(ConfigurationValueHistory history) =>
        history with { DefinitionKey = Key(history.DefinitionKey) };

    public async Task<IReadOnlyList<ConfigurationValueHistory>> QueryHistoryAsync(DateTimeOffset? from, DateTimeOffset? to,
        string? definitionKey, LogicalPath? logicalPath, string? mutationGroupId, CancellationToken cancellationToken) =>
        FilterHistory((await ReadAsync(cancellationToken)).Histories, from, to, definitionKey, logicalPath, mutationGroupId, null).ToArray();

    private static IEnumerable<ConfigurationValueHistory> FilterHistory(IEnumerable<ConfigurationValueHistory> histories,
        DateTimeOffset? from, DateTimeOffset? to, string? definitionKey, LogicalPath? path, string? groupId,
        ConfigurationMutationTargetKind? targetKind) =>
        histories.Where(history => (from is null || history.ModifiedTime >= from)
            && (to is null || history.ModifiedTime <= to)
            && (definitionKey is null || Same(history.DefinitionKey, definitionKey))
            && (path is null || history.LogicalPath == path)
            && (groupId is null || Same(groupId, history.MutationGroupId))
            && (targetKind is null || history.TargetKind == targetKind))
        .OrderByDescending(history => history.ModifiedTime).ThenByDescending(history => history.Version)
        .ThenByDescending(history => history.HistoryId, StringComparer.Ordinal);

    public async Task<ConfigurationHistoryPageResult> QueryHistoryPageAsync(ConfigurationHistoryPageRequest request,
        CancellationToken cancellationToken)
    {
        request.Validate();
        var data = await ReadAsync(cancellationToken);
        var units = FilterHistory(data.Histories, request.From, request.To, request.DefinitionKey, request.LogicalPath,
                request.MutationGroupId, request.TargetKind)
            .GroupBy(history => (Kind: history.MutationGroupId is null ? ConfigurationHistoryUnitKind.StandaloneHistory
                : ConfigurationHistoryUnitKind.MutationGroup, Id: history.MutationGroupId ?? history.HistoryId))
            .Select(group => new HistoryUnit(group.ToArray(), new ConfigurationHistoryCursor
            {
                UnitKind = group.Key.Kind, UnitId = group.Key.Id,
                ModifiedTime = group.Max(history => history.ModifiedTime), Version = group.Max(history => history.Version)
            }))
            .OrderByDescending(unit => unit.Cursor.ModifiedTime).ThenByDescending(unit => unit.Cursor.Version)
            .ThenByDescending(unit => unit.Cursor.UnitKind).ThenByDescending(unit => unit.Cursor.UnitId, StringComparer.Ordinal)
            .Where(unit => request.Cursor is null || Compare(unit.Cursor, request.Cursor) < 0)
            .Take(request.PageSize + 1).ToArray();
        var page = units.Take(request.PageSize).ToArray();
        var more = units.Length > page.Length;
        return new()
        {
            Items = page.SelectMany(unit => unit.Rows).ToArray(), HasMore = more,
            NextCursor = more ? page[^1].Cursor : null
        };
    }

    private static int Compare(ConfigurationHistoryCursor left, ConfigurationHistoryCursor right)
    {
        var comparison = left.ModifiedTime.CompareTo(right.ModifiedTime);
        if (comparison != 0) return comparison;
        comparison = left.Version.CompareTo(right.Version);
        if (comparison != 0) return comparison;
        comparison = left.UnitKind.CompareTo(right.UnitKind);
        return comparison != 0 ? comparison : string.CompareOrdinal(left.UnitId, right.UnitId);
    }

    public async Task<ConfigurationValueHistory?> GetHistoryByIdAsync(string historyId, CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Histories.FirstOrDefault(history => Same(history.HistoryId, historyId));

    public async Task<IReadOnlyList<ConfigurationValueHistory>> GetHistoriesByIdsAsync(IReadOnlyCollection<string> historyIds,
        CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Histories.Where(history => historyIds.Contains(history.HistoryId, StringComparer.OrdinalIgnoreCase)).ToArray();

    public Task UpsertGroupAsync(ConfigurationMutationGroup group, CancellationToken cancellationToken) =>
        WriteAsync(data => { data.Groups[group.GroupId] = group; return true; }, cancellationToken);

    public async Task<IReadOnlyList<ConfigurationMutationGroup>> ListGroupsAsync(DateTimeOffset? from, DateTimeOffset? to,
        string? definitionKey, CancellationToken cancellationToken) =>
        FilterGroups((await ReadAsync(cancellationToken)).Groups.Values, from, to, definitionKey).ToArray();

    private static IEnumerable<ConfigurationMutationGroup> FilterGroups(IEnumerable<ConfigurationMutationGroup> groups,
        DateTimeOffset? from, DateTimeOffset? to, string? key) =>
        groups.Where(group => (from is null || group.CreatedTime >= from) && (to is null || group.CreatedTime <= to)
            && (key is null || group.DefinitionKeys.Contains(key, StringComparer.OrdinalIgnoreCase)))
            .OrderByDescending(group => group.CreatedTime).ThenByDescending(group => group.GroupId, StringComparer.Ordinal);

    public async Task<ConfigurationMutationGroupPageResult> QueryGroupsPageAsync(ConfigurationMutationGroupPageRequest request,
        CancellationToken cancellationToken)
    {
        request.Validate();
        var data = await ReadAsync(cancellationToken);
        var groups = FilterGroups(data.Groups.Values, request.From, request.To, request.DefinitionKey)
            .Where(group => request.Cursor is null || group.CreatedTime < request.Cursor.CreatedTime
                || group.CreatedTime == request.Cursor.CreatedTime && string.CompareOrdinal(group.GroupId, request.Cursor.GroupId) < 0)
            .Take(request.PageSize + 1).ToArray();
        var page = groups.Take(request.PageSize).ToArray();
        var more = groups.Length > page.Length;
        return new()
        {
            Items = page, HasMore = more,
            NextCursor = more ? new() { CreatedTime = page[^1].CreatedTime, GroupId = page[^1].GroupId } : null
        };
    }

    public async Task<ConfigurationMutationGroup?> GetGroupAsync(string groupId, CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Groups.GetValueOrDefault(groupId);

    public Task<ConfigurationSnapshotDetail> CaptureStoreSnapshotAsync(ConfigurationSnapshotWrite scope,
        CancellationToken cancellationToken) => WriteAsync(data => CaptureStoreSnapshot(data, scope), cancellationToken);

    private static ConfigurationSnapshotDetail CaptureStoreSnapshot(StoreData data, ConfigurationSnapshotWrite scope) =>
        AppendSnapshot(data, scope with
        {
            Definitions = scope.Definitions.Select(entry => entry with
            {
                RawJson = data.Values.GetValueOrDefault(Key(entry.DefinitionKey))?.Json
            }).ToArray()
        });

    public Task<ConfigurationSnapshotDetail> AppendSnapshotAsync(ConfigurationSnapshotWrite request,
        CancellationToken cancellationToken) => WriteAsync(data => AppendSnapshot(data, request), cancellationToken);

    private static ConfigurationSnapshotDetail AppendSnapshot(StoreData data, ConfigurationSnapshotWrite request)
    {
        var definitions = request.Definitions.Select(definition => definition with { DefinitionKey = Key(definition.DefinitionKey) }).ToArray();
        var snapshot = new ConfigurationSnapshotDetail
        {
            Summary = new()
            {
                SnapshotId = ++data.LastSnapshotId, MutationGroupId = request.MutationGroupId, TriggerDefinitionKeys = request.TriggerDefinitionKeys.Select(Key).Distinct().ToArray(),
                DefinitionKeys = definitions.Select(definition => definition.DefinitionKey).ToArray(),
                DefinitionCount = request.Definitions.Count, CreatedTime = request.CreatedTime, ModifierId = request.ModifierId,
                ModifierName = request.ModifierName, Reason = request.Reason
            },
            Definitions = definitions
        };
        data.Snapshots.Add(snapshot);
        return snapshot;
    }

    public async Task<IReadOnlyList<ConfigurationSnapshotSummary>> ListSnapshotsAsync(DateTimeOffset? from, DateTimeOffset? to,
        string? definitionKey, int limit, CancellationToken cancellationToken, long? beforeId = null) =>
        (await ReadAsync(cancellationToken)).Snapshots.Select(version => version.Summary)
            .Where(summary => (beforeId is null || summary.SnapshotId < beforeId) && (from is null || summary.CreatedTime >= from) && (to is null || summary.CreatedTime <= to)
                && (definitionKey is null || summary.DefinitionKeys.Contains(definitionKey, StringComparer.OrdinalIgnoreCase)))
            .OrderByDescending(summary => summary.SnapshotId).Take(Math.Clamp(limit, 1, 500)).ToArray();

    public async Task<ConfigurationSnapshotDetail?> GetSnapshotAsync(long snapshotId, CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Snapshots.FirstOrDefault(item => item.Summary.SnapshotId == snapshotId);

    public async Task<ConfigurationSnapshotDetail?> GetSnapshotByMutationGroupAsync(string mutationGroupId, CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Snapshots.FirstOrDefault(item => Same(item.Summary.MutationGroupId, mutationGroupId));

    public Task DeleteSnapshotAsync(long snapshotId, CancellationToken cancellationToken, bool protectLatest = false) => WriteAsync(data =>
    {
        if (!data.Snapshots.Any(item => item.Summary.SnapshotId == snapshotId))
            throw new KeyNotFoundException($"Configuration snapshot {snapshotId} was not found.");
        if (protectLatest && data.Snapshots.Max(item => item.Summary.SnapshotId) == snapshotId)
            throw new InvalidOperationException("The latest snapshot cannot be deleted.");
        data.Snapshots.RemoveAll(item => item.Summary.SnapshotId == snapshotId);
        return true;
    }, cancellationToken);

    public Task PublishAsync(ConfigurationDefinitionPublicationBatch batch, CancellationToken cancellationToken) => WriteAsync(data =>
    {
        var incoming = batch.Publications.ToDictionary(publication => Key(publication.Definition.DefinitionKey));
        var excluded = batch.ExcludedDefinitionKeys.Select(Key).ToHashSet();
        foreach (var key in data.Definitions.Keys.Concat(incoming.Keys).Distinct().ToArray())
        {
            if (excluded.Contains(key)) continue;
            data.Definitions.TryGetValue(key, out var previous);
            incoming.TryGetValue(key, out var publication);
            if (publication is null && (previous is null || !previous.PublisherStates.Any(state => Same(state.PublisherKey, batch.Publisher.PublisherKey))))
                continue;
            var states = previous?.PublisherStates.Where(state => !Same(state.PublisherKey, batch.Publisher.PublisherKey)).ToList() ?? [];
            if (publication is not null)
                states.Add(new()
                {
                    PublisherKey = batch.Publisher.PublisherKey.ToUpperInvariant(), PublisherVersion = batch.Publisher.Version,
                    ObservationKind = publication.ReloadBehaviorObservation.Kind, ReloadBehavior = publication.ReloadBehaviorObservation.Behavior
                });
            var behavior = ConfigurationReloadBehaviorObservation.Aggregate(states.Select(state => new ConfigurationReloadBehaviorObservation(state.ObservationKind, state.ReloadBehavior)));
            var next = publication is null ? previous! with { ReloadBehavior = behavior.ToString() } : DefinitionRow.Create(publication.Definition, behavior);
            var changed = previous is null || next.CanonicalFields() != previous.CanonicalFields();
            var schemaChanged = previous is not null && previous.SchemaHash != next.SchemaHash;
            next = next with
            {
                PublisherStates = states.ToArray(),
                DefinitionRevision = (previous?.DefinitionRevision ?? 0) + (changed ? 1 : 0),
                SchemaVersion = previous is null ? Math.Max(1, next.SchemaVersion)
                    : schemaChanged ? Math.Max(previous.SchemaVersion, next.SchemaVersion) + 1 : previous.SchemaVersion,
                Histories = previous?.Histories ?? []
            };
            if (changed)
                next = next with { Histories = next.Histories.Prepend(next.CreateHistory(previous, batch.Publisher)).ToArray() };
            data.Definitions[key] = next;
        }
        return true;
    }, cancellationToken);

    public Task RetirePublisherAsync(ConfigurationPublisherIdentity publisher, CancellationToken cancellationToken) =>
        PublishAsync(ConfigurationDefinitionPublicationBatch.Create(publisher, []), cancellationToken);

    public async Task<IReadOnlyList<ConfigurationPublishedDefinitionEntry>> ListPublishedDefinitionEntriesAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Definitions.Values
            .OrderBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(row => ConfigurationPublishedDefinitionEntry.Materialize(row.ToRecord(Descriptor.StoreKey))).ToArray();

    public async Task<ConfigurationPublishedDefinitionEntry?> GetPublishedDefinitionEntryAsync(string definitionKey,
        CancellationToken cancellationToken)
    {
        var row = (await ReadAsync(cancellationToken)).Definitions.GetValueOrDefault(Key(definitionKey));
        return row is null ? null : ConfigurationPublishedDefinitionEntry.Materialize(row.ToRecord(Descriptor.StoreKey));
    }

    public async Task<ConfigurationDefinitionPublicationOverview> GetDefinitionPublicationOverviewAsync(string definitionKey,
        int limit, CancellationToken cancellationToken)
    {
        var row = RequireDefinition(await ReadAsync(cancellationToken), definitionKey);
        return new()
        {
            DefinitionKey = row.DefinitionKey, LifecycleState = row.LifecycleState, DefinitionRevision = row.DefinitionRevision,
            SchemaVersion = row.SchemaVersion, ReloadBehavior = Enum.Parse<ConfigurationReloadBehavior>(row.ReloadBehavior),
            PublisherStates = row.PublisherStates, RevisionHistories = row.Histories.Take(Math.Clamp(limit, 1, 200)).ToArray()
        };
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<ConfigurationDefinitionPublisherState>>> GetDefinitionPublisherStatesAsync(
        IReadOnlyCollection<string> definitionKeys, CancellationToken cancellationToken)
    {
        var data = await ReadAsync(cancellationToken);
        return definitionKeys.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(key => key,
            key => data.Definitions.GetValueOrDefault(Key(key))?.PublisherStates ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public async Task<ConfigurationDefinitionPurgePreview> PreviewDefinitionPurgeAsync(string definitionKey,
        CancellationToken cancellationToken)
    {
        var data = await ReadAsync(cancellationToken);
        var row = RequireDefinition(data, definitionKey);
        var value = data.Values.GetValueOrDefault(Key(definitionKey));
        var histories = data.Histories.Where(history => Same(history.DefinitionKey, definitionKey)).ToArray();
        return new()
        {
            DefinitionKey = row.DefinitionKey, DisplayName = row.DisplayName, DefinitionRevision = row.DefinitionRevision,
            LifecycleState = row.LifecycleState, ActivePublisherKeys = row.PublisherStates.Select(state => state.PublisherKey).ToArray(),
            HasEffectiveValue = value is not null, EffectiveValueVersion = value?.Version,
            PublicationHistoryCount = row.Histories.Count, RetainedValueHistoryCount = histories.Length,
            RetainedMutationGroupCount = histories.Select(history => history.MutationGroupId).OfType<string>().Distinct().Count(),
            RetainedSnapshotCount = data.Snapshots.Count(version => version.Summary.DefinitionKeys.Contains(definitionKey, StringComparer.OrdinalIgnoreCase))
        };
    }

    public Task PurgeDefinitionAsync(ConfigurationDefinitionPurgeRequest request, CancellationToken cancellationToken) => WriteAsync(data =>
    {
        var row = RequireDefinition(data, request.DefinitionKey);
        if (row.PublisherStates.Count != 0)
            throw new ConfigurationConcurrencyConflictException($"Definition '{request.DefinitionKey}' is active and cannot be purged.");
        if (row.DefinitionRevision != request.ExpectedDefinitionRevision)
            throw new ConfigurationConcurrencyConflictException($"Expected definition revision {request.ExpectedDefinitionRevision}, but current revision is {row.DefinitionRevision}.");
        data.Definitions.Remove(Key(request.DefinitionKey));
        data.Values.Remove(Key(request.DefinitionKey));
        return true;
    }, cancellationToken);

    private static DefinitionRow RequireDefinition(StoreData data, string key) =>
        data.Definitions.GetValueOrDefault(Key(key)) ?? throw new KeyNotFoundException($"Definition '{key}' was not found.");

    private static string Key(string key) => ConfigurationDefinitionKey.Normalize(key);
    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private sealed class StoreData
    {
        public Dictionary<string, DefinitionRow> Definitions { get; init; } = [];
        public Dictionary<string, ConfigurationEffectiveValueDocument> Values { get; init; } = [];
        public List<ConfigurationValueHistory> Histories { get; init; } = [];
        public Dictionary<string, ConfigurationMutationGroup> Groups { get; init; } = [];
        public List<ConfigurationSnapshotDetail> Snapshots { get; init; } = [];
        public long LastSnapshotId { get; set; }
    }

    private sealed record HistoryUnit(IReadOnlyList<ConfigurationValueHistory> Rows, ConfigurationHistoryCursor Cursor);

    private sealed class LogicalPathConverter : JsonConverter<LogicalPath>
    {
        public override LogicalPath Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => LogicalPath.Parse(reader.GetString()!);
        public override void Write(Utf8JsonWriter writer, LogicalPath value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToCanonicalString());
    }

    private sealed record DefinitionRow
    {
        public required string DefinitionKey { get; init; }
        public required string DisplayName { get; init; }
        public required string SectionPath { get; init; }
        public string? Description { get; init; }
        public required string ClrTypeName { get; init; }
        public required string FromProject { get; init; }
        public string? Category { get; init; }
        public required string SchemaHash { get; init; }
        public required string SchemaJson { get; init; }
        public required string ReloadBehavior { get; init; }
        public int DefinitionRevision { get; init; }
        public int SchemaVersion { get; init; }
        public IReadOnlyList<ConfigurationDefinitionPublisherState> PublisherStates { get; init; } = [];
        public IReadOnlyList<ConfigurationDefinitionPublishHistory> Histories { get; init; } = [];
        public ConfigurationDefinitionLifecycleState LifecycleState => PublisherStates.Count == 0
            ? ConfigurationDefinitionLifecycleState.Retired : ConfigurationDefinitionLifecycleState.Active;

        internal static DefinitionRow Create(ConfigurationDefinition definition, ConfigurationReloadBehavior behavior) => new()
        {
            DefinitionKey = Key(definition.DefinitionKey), DisplayName = definition.DisplayName, SectionPath = definition.SectionPath,
            Description = definition.Description, ClrTypeName = ConfigurationDefinitionSchemaCodec.ToCompactClrTypeName(definition.ClrTypeName),
            FromProject = definition.FromProject, Category = definition.Category, SchemaHash = definition.SchemaHash,
            SchemaJson = ConfigurationDefinitionSchemaCodec.SerializeSchema(definition), SchemaVersion = definition.SchemaVersion,
            ReloadBehavior = behavior.ToString()
        };

        internal (string DisplayName, string SectionPath, string? Description, string ClrTypeName, string FromProject,
            string? Category, string SchemaHash, string SchemaJson, string ReloadBehavior) CanonicalFields() =>
            (DisplayName, SectionPath, Description, ClrTypeName, FromProject, Category, SchemaHash, SchemaJson, ReloadBehavior);

        internal ConfigurationPublishedDefinitionRecord ToRecord(string storeKey) => new()
        {
            StoreKey = storeKey, DefinitionKey = DefinitionKey, DisplayName = DisplayName, SectionPath = SectionPath,
            Description = Description, ClrTypeName = ClrTypeName, FromProject = FromProject, Category = Category,
            SchemaHash = SchemaHash, SchemaJson = SchemaJson, ReloadBehavior = ReloadBehavior, DefinitionRevision = DefinitionRevision,
            SchemaVersion = SchemaVersion, LifecycleState = LifecycleState
        };

        internal ConfigurationDefinitionPublishHistory CreateHistory(DefinitionRow? previous, ConfigurationPublisherIdentity publisher)
        {
            var kind = previous is null ? ConfigurationDefinitionPublishChangeKind.Created : previous.SchemaHash != SchemaHash
                ? ConfigurationDefinitionPublishChangeKind.SchemaChanged : ConfigurationDefinitionPublishChangeKind.MetadataChanged;
            var changes = new List<object>();
            void Add(string field, string? before, string? after)
            {
                if (before != after) changes.Add(new { Field = field, PreviousValue = before, NewValue = after });
            }
            Add(nameof(DisplayName), previous?.DisplayName, DisplayName);
            Add(nameof(SectionPath), previous?.SectionPath, SectionPath);
            Add(nameof(Description), previous?.Description, Description);
            Add(nameof(ClrTypeName), previous?.ClrTypeName, ClrTypeName);
            Add(nameof(FromProject), previous?.FromProject, FromProject);
            Add(nameof(Category), previous?.Category, Category);
            Add(nameof(SchemaHash), previous?.SchemaHash, SchemaHash);
            Add(nameof(ReloadBehavior), previous?.ReloadBehavior, ReloadBehavior);
            return new()
            {
                HistoryId = Guid.CreateVersion7().ToString("D"), DefinitionKey = DefinitionKey, SectionPath = SectionPath,
                DisplayName = DisplayName, Description = Description, FromProject = FromProject, Category = Category,
                ChangeKind = kind, DefinitionRevision = DefinitionRevision, PreviousSchemaVersion = previous?.SchemaVersion,
                NewSchemaVersion = SchemaVersion, PreviousSchemaHash = previous?.SchemaHash, NewSchemaHash = SchemaHash,
                PreviousSchemaJson = previous?.SchemaJson, NewSchemaJson = SchemaJson,
                ChangeSummaryJson = JsonSerializer.Serialize(new { ChangeKind = kind.ToString(), Changes = changes }),
                PublisherId = publisher.InstanceId, PublisherName = publisher.Name, PublisherVersion = publisher.Version,
                PublishedTime = DateTimeOffset.UtcNow
            };
        }
    }
}
