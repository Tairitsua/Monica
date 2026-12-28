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
        SupportsEffectiveValues = true, SupportsHistory = true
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

    private static ConfigurationEffectiveValueDocument Save(StoreData data, ConfigurationEffectiveValueSaveRequest request)
    {
        var key = Key(request.Definition.DefinitionKey);
        if (request.Definition.Kind != ConfigurationKind.Managed)
            throw new InvalidOperationException("Startup configuration cannot be persisted.");
        var previous = data.Values.GetValueOrDefault(key);
        var version = previous?.Version ?? 0;
        if (request.ExpectedVersion != version)
            throw new ConfigurationConcurrencyConflictException($"Expected version {request.ExpectedVersion} for '{key}', but current version is {version}.");
        using var document = request.Json is null ? null : JsonDocument.Parse(request.Json);
        var saved = new ConfigurationEffectiveValueDocument
        {
            DefinitionKey = key, Json = document?.RootElement.GetRawText(), Version = checked(version + 1),
            LastModifiedTime = DateTimeOffset.UtcNow,
            LastModifierId = request.Context.ModifierId, LastModifierName = request.Context.ModifierName
        };
        data.Values[key] = saved;
        return saved;
    }

    public Task<ConfigurationMutationBatchCommitResult> CommitAsync(ConfigurationMutationBatchCommitRequest request,
        CancellationToken cancellationToken) => WriteAsync(data =>
    {
        foreach (var (key, version) in request.ExpectedVersions)
            if ((data.Values.GetValueOrDefault(Key(key))?.Version ?? 0) != version)
                throw new ConfigurationConcurrencyConflictException($"Configuration '{key}' changed during review.");
        var documents = new Dictionary<string, ConfigurationEffectiveValueDocument?>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in request.Items)
        {
            var key = Key(item.SaveRequest.Definition.DefinitionKey);
            var saved = Save(data, item.SaveRequest);
            documents[key] = saved;
            data.Histories.AddRange(item.Histories.Select(history => history with
            {
                DefinitionKey = key, Version = saved.Version, MutationGroupId = request.MutationGroup.GroupId
            }));
        }
        if (documents.Count == 0) return new ConfigurationMutationBatchCommitResult { MutationGroup = request.MutationGroup };
        data.Groups.Add(request.MutationGroup.GroupId, request.MutationGroup);
        if (request.Snapshot is { } snapshot) CaptureStoreSnapshot(data, snapshot);
        return new ConfigurationMutationBatchCommitResult { MutationGroup = request.MutationGroup, Documents = documents };
    }, cancellationToken);

    public async Task<IReadOnlyList<ConfigurationValueHistory>> QueryHistoryAsync(DateTimeOffset? from, DateTimeOffset? to,
        string? definitionKey, LogicalPath? logicalPath, string? mutationGroupId, CancellationToken cancellationToken) =>
        FilterHistory((await ReadAsync(cancellationToken)).Histories, from, to, definitionKey, logicalPath, mutationGroupId).ToArray();

    private static IEnumerable<ConfigurationValueHistory> FilterHistory(IEnumerable<ConfigurationValueHistory> histories,
        DateTimeOffset? from, DateTimeOffset? to, string? definitionKey, LogicalPath? path, string? groupId) =>
        histories.Where(history => (from is null || history.ModifiedTime >= from)
            && (to is null || history.ModifiedTime <= to)
            && (definitionKey is null || Same(history.DefinitionKey, definitionKey))
            && (path is null || history.LogicalPath == path)
            && (groupId is null || Same(groupId, history.MutationGroupId)))
        .OrderByDescending(history => history.ModifiedTime).ThenByDescending(history => history.Version)
        .ThenByDescending(history => history.HistoryId, StringComparer.Ordinal);

    public async Task<ConfigurationHistoryPageResult> QueryHistoryPageAsync(ConfigurationHistoryPageRequest request,
        CancellationToken cancellationToken)
    {
        request.Validate();
        var data = await ReadAsync(cancellationToken);
        var units = FilterHistory(data.Histories, request.From, request.To, request.DefinitionKey, request.LogicalPath,
                request.MutationGroupId)
            .GroupBy(history => history.MutationGroupId)
            .Select(group => new HistoryUnit(group.ToArray(), new ConfigurationHistoryCursor
            {
                GroupId = group.Key, ModifiedTime = group.Max(history => history.ModifiedTime)
            }))
            .OrderByDescending(unit => unit.Cursor.ModifiedTime).ThenByDescending(unit => unit.Cursor.GroupId, StringComparer.Ordinal)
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
        return comparison != 0 ? comparison : string.CompareOrdinal(left.GroupId, right.GroupId);
    }

    public async Task<ConfigurationValueHistory?> GetHistoryByIdAsync(string historyId, CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Histories.FirstOrDefault(history => Same(history.HistoryId, historyId));

    public async Task<IReadOnlyList<ConfigurationValueHistory>> GetHistoriesByIdsAsync(IReadOnlyCollection<string> historyIds,
        CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Histories.Where(history => historyIds.Contains(history.HistoryId, StringComparer.OrdinalIgnoreCase)).ToArray();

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

    public async Task<IReadOnlyDictionary<string, long>> GetVersionsAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Values.ToDictionary(item => item.Key, item => item.Value.Version, StringComparer.OrdinalIgnoreCase);

    public Task PurgeDefinitionAsync(ConfigurationDefinitionPurgeRequest request, CancellationToken cancellationToken) =>
        WriteAsync(data =>
        {
            var key = Key(request.DefinitionKey);
            if (!data.Values.TryGetValue(key, out var existing) || existing.Version != request.ExpectedVersion)
                throw new ConfigurationConcurrencyConflictException($"Configuration '{key}' changed during review.");
            return data.Values.Remove(key);
        }, cancellationToken);

    private static string Key(string key) => ConfigurationDefinitionKey.Normalize(key);
    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private sealed class StoreData
    {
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

}
