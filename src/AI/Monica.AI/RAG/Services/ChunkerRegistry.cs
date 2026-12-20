using Microsoft.Extensions.Options;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.RAG.Abstractions;
using Monica.AI.RAG.Models;

namespace Monica.AI.RAG.Services;

/// <summary>
/// Resolves chunkers and manages persisted extension routing.
/// </summary>
internal sealed class ChunkerRegistry(
    IEnumerable<IDocumentChunker> chunkers,
    IOptionsMonitor<ChunkerRoutingConfiguration> routing)
{
    private readonly IReadOnlyList<IDocumentChunker> _chunkers = chunkers.ToList();

    private readonly Dictionary<string, IDocumentChunker> _chunkersById = chunkers
        .GroupBy(c => c.ChunkerId, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, List<IDocumentChunker>> _chunkersByExtension = chunkers
        .SelectMany(c => c.SupportedExtensions.Select(ext => (Extension: NormalizeExtension(ext), Chunker: c)))
        .GroupBy(x => x.Extension, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(
            g => g.Key,
            g => g.Select(x => x.Chunker).DistinctBy(x => x.ChunkerId, StringComparer.OrdinalIgnoreCase).ToList(),
            StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<ChunkerDescriptor> GetChunkers()
    {
        return _chunkers
            .Select(c => new ChunkerDescriptor
            {
                ChunkerId = c.ChunkerId,
                DisplayName = c.DisplayName,
                Description = c.Description,
                WindowPolicy = c.WindowPolicy,
                SupportedExtensions = c.SupportedExtensions
                    .Select(NormalizeExtension)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            })
            .OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<ChunkerRouteDescriptor> GetRoutes(ChunkerRoutingConfiguration? draft = null)
    {
        var settings = draft ?? routing.CurrentValue;
        return _chunkersByExtension
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(x =>
            {
                var selected = ResolveDefaultChunkerId(settings, x.Key, x.Value);
                return new ChunkerRouteDescriptor
                {
                    Extension = x.Key,
                    DefaultChunkerId = selected,
                    CandidateChunkerIds = x.Value
                        .Select(c => c.ChunkerId)
                        .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                        .ToList()
                };
            })
            .ToList();
    }

    public ChunkerManagementState GetManagementState() => new()
    {
        Chunkers = GetChunkers(),
        Routes = GetRoutes()
    };

    public Task<IDocumentChunker> ResolveChunkerAsync(
        string documentPath,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var extension = NormalizeExtension(KnowledgeDocumentPathPolicy.GetExtension(documentPath));
        if (!_chunkersByExtension.TryGetValue(extension, out var candidates) || candidates.Count == 0)
        {
            throw new NotSupportedException($"No chunker registered for extension '{extension}'.");
        }

        var selectedChunkerId = ResolveDefaultChunkerId(routing.CurrentValue, extension, candidates);
        return Task.FromResult(_chunkersById[selectedChunkerId]);
    }

    public bool TryGetChunker(string chunkerId, out IDocumentChunker? chunker)
    {
        return _chunkersById.TryGetValue(chunkerId, out chunker);
    }

    private string ResolveDefaultChunkerId(ChunkerRoutingConfiguration settings, string extension, IReadOnlyList<IDocumentChunker> candidates)
    {
        if (settings.DefaultChunkers.TryGetValue(extension, out var configuredChunkerId)
            && _chunkersById.TryGetValue(configuredChunkerId, out var configuredChunker)
            && candidates.Any(x => string.Equals(x.ChunkerId, configuredChunker.ChunkerId, StringComparison.OrdinalIgnoreCase)))
        {
            return configuredChunker.ChunkerId;
        }

        return candidates[0].ChunkerId;
    }

    private static string NormalizeExtension(string extension)
    {
        var normalized = extension.Trim();
        if (normalized.Length == 0)
        {
            return normalized;
        }

        return normalized.StartsWith(".", StringComparison.Ordinal)
            ? normalized.ToLowerInvariant()
            : $".{normalized.ToLowerInvariant()}";
    }
}
