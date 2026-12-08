using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.AI.KnowledgeBase.Abstractions;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.Storage.Providers;
using Monica.Modules;
using Monica.Tool.Runtime;
using DocumentIndexStateModel = Monica.AI.KnowledgeBase.Models.DocumentIndexState;
using KnowledgeBaseModel = Monica.AI.KnowledgeBase.Models.KnowledgeBase;

namespace Monica.AI.KnowledgeBase.Providers;

/// <summary>
/// File-backed unified state store for knowledge bases and document index states.
/// </summary>
internal sealed class FileDocumentIndexStateStore(
    IOptions<ModuleKnowledgeBaseOption> options,
    ILogger<FileDocumentIndexStateStore> logger) : IDocumentIndexStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath =
        Path.GetFullPath(RuntimePathHelper.GetRelativePathInRunningPath(options.Value.DocumentIndexStateStoreFilePath));

    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<IReadOnlyList<KnowledgeBaseModel>> GetKnowledgeBasesAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            return payload.KnowledgeBases.Select(CloneKnowledgeBase).ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<KnowledgeBaseModel?> GetKnowledgeBaseAsync(string knowledgeBaseId, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            var kb = payload.KnowledgeBases.FirstOrDefault(item =>
                string.Equals(item.Id, knowledgeBaseId, StringComparison.OrdinalIgnoreCase));
            return kb is null ? null : CloneKnowledgeBase(kb);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task UpsertKnowledgeBaseAsync(KnowledgeBaseModel knowledgeBase, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            var index = payload.KnowledgeBases.FindIndex(item =>
                string.Equals(item.Id, knowledgeBase.Id, StringComparison.OrdinalIgnoreCase));

            if (index >= 0)
            {
                payload.KnowledgeBases[index] = CloneKnowledgeBase(knowledgeBase);
            }
            else
            {
                payload.KnowledgeBases.Add(CloneKnowledgeBase(knowledgeBase));
            }

            await WriteAsync(payload, ct);
            logger.LogDebug("Upserted knowledge base '{KbId}' into {Path}", knowledgeBase.Id, _filePath);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteKnowledgeBaseAsync(string knowledgeBaseId, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            var removed = payload.KnowledgeBases.RemoveAll(item =>
                string.Equals(item.Id, knowledgeBaseId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
            {
                return;
            }

            payload.DocumentStates.RemoveAll(item =>
                string.Equals(item.KnowledgeBaseId, knowledgeBaseId, StringComparison.OrdinalIgnoreCase));
            await WriteAsync(payload, ct);
            logger.LogDebug("Deleted knowledge base '{KbId}' from {Path}", knowledgeBaseId, _filePath);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<DocumentIndexStateModel>> GetDocumentStatesAsync(
        string knowledgeBaseId,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            return payload.DocumentStates
                .Where(item => string.Equals(item.KnowledgeBaseId, knowledgeBaseId, StringComparison.OrdinalIgnoreCase))
                .Select(CloneDocumentState)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<DocumentIndexStateModel>> GetAllDocumentStatesAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            return payload.DocumentStates.Select(CloneDocumentState).ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<DocumentIndexStateModel?> GetDocumentStateAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            var state = payload.DocumentStates.FirstOrDefault(item =>
                string.Equals(item.KnowledgeBaseId, knowledgeBaseId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.DocumentPath, documentPath, StringComparison.OrdinalIgnoreCase));
            return state is null ? null : CloneDocumentState(state);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<KnowledgeBaseDocumentImportResult> AddPendingDocumentStatesAsync(
        string knowledgeBaseId,
        IEnumerable<DocumentIndexStateModel> states,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            var existingPaths = payload.DocumentStates
                .Where(state => string.Equals(state.KnowledgeBaseId, knowledgeBaseId, StringComparison.OrdinalIgnoreCase))
                .Select(state => state.DocumentPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var addedCount = 0;
            var skippedCount = 0;
            foreach (var state in states)
            {
                ct.ThrowIfCancellationRequested();
                if (!existingPaths.Add(state.DocumentPath))
                {
                    skippedCount++;
                    continue;
                }

                payload.DocumentStates.Add(PrepareDocumentState(state, existing: null));
                addedCount++;
            }

            if (addedCount > 0)
            {
                await WriteAsync(payload, ct);
            }

            return new KnowledgeBaseDocumentImportResult(addedCount, skippedCount);
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task UpsertDocumentStateAsync(DocumentIndexStateModel state, CancellationToken ct = default)
        => WriteDocumentStateAsync(state, insertIfMissing: true, ct);

    public Task UpdateDocumentStateIfExistsAsync(DocumentIndexStateModel state, CancellationToken ct = default)
        => WriteDocumentStateAsync(state, insertIfMissing: false, ct);

    private async Task WriteDocumentStateAsync(DocumentIndexStateModel state, bool insertIfMissing, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            var index = payload.DocumentStates.FindIndex(item =>
                string.Equals(item.KnowledgeBaseId, state.KnowledgeBaseId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.DocumentPath, state.DocumentPath, StringComparison.OrdinalIgnoreCase));

            if (index < 0 && !insertIfMissing)
            {
                return;
            }

            var existing = index >= 0 ? payload.DocumentStates[index] : null;
            var normalized = PrepareDocumentState(state, existing);

            if (index >= 0)
            {
                payload.DocumentStates[index] = normalized;
            }
            else
            {
                payload.DocumentStates.Add(normalized);
            }

            await WriteAsync(payload, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteDocumentStateAsync(
        string knowledgeBaseId,
        string documentPath,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            var removed = payload.DocumentStates.RemoveAll(item =>
                string.Equals(item.KnowledgeBaseId, knowledgeBaseId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.DocumentPath, documentPath, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                await WriteAsync(payload, ct);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteKnowledgeBaseDocumentStatesAsync(string knowledgeBaseId, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var payload = await ReadAsync(ct);
            var removed = payload.DocumentStates.RemoveAll(item =>
                string.Equals(item.KnowledgeBaseId, knowledgeBaseId, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                await WriteAsync(payload, ct);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<DocumentIndexStateStorePayload> ReadAsync(CancellationToken ct)
    {
        await using var stream = AtomicFileStorage.OpenReadOrNull(_filePath);
        if (stream is null)
        {
            return new DocumentIndexStateStorePayload();
        }

        return await JsonSerializer.DeserializeAsync<DocumentIndexStateStorePayload>(stream, JsonOptions, ct)
               ?? throw new InvalidDataException("The document index state file contains no state.");
    }

    private Task WriteAsync(DocumentIndexStateStorePayload payload, CancellationToken ct)
        => AtomicFileStorage.WriteJsonAsync(_filePath, payload, JsonOptions, flushToDisk: true, ct);

    private static DocumentIndexStateModel PrepareDocumentState(DocumentIndexStateModel state, DocumentIndexStateModel? existing)
    {
        var next = CloneDocumentState(state);
        next.RowVersion = existing is null
            ? Math.Max(1, state.RowVersion)
            : Math.Max(existing.RowVersion + 1, state.RowVersion + 1);
        if (next.UpdatedAt == default)
        {
            next.UpdatedAt = DateTimeOffset.UtcNow;
        }

        return next;
    }

    private static KnowledgeBaseModel CloneKnowledgeBase(KnowledgeBaseModel kb)
        => kb with { };

    private static DocumentIndexStateModel CloneDocumentState(DocumentIndexStateModel state)
    {
        return new DocumentIndexStateModel
        {
            KnowledgeBaseId = state.KnowledgeBaseId,
            DocumentPath = state.DocumentPath,
            DocumentName = state.DocumentName,
            Status = state.Status,
            ChunkCount = state.ChunkCount,
            Progress = state.Progress,
            IndexedAt = state.IndexedAt,
            ErrorMessage = state.ErrorMessage,
            UpdatedAt = state.UpdatedAt,
            RowVersion = state.RowVersion,
            ChunkerId = state.ChunkerId,
            SourceKind = state.SourceKind,
            SourceGroupKey = state.SourceGroupKey
        };
    }

    private sealed class DocumentIndexStateStorePayload
    {
        public List<KnowledgeBaseModel> KnowledgeBases { get; init; } = [];

        public List<DocumentIndexStateModel> DocumentStates { get; init; } = [];
    }
}
