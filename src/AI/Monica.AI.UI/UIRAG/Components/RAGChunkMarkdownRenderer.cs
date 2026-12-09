using Markdig.Syntax;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.Localization;
using Monica.AI.RAG.Models;
using Monica.AI.UI.Localization;
using Monica.UI.Shared.Components.Markdown;
using MudBlazor;
using Block = Markdig.Syntax.Block;

namespace Monica.AI.UI.UIRAG.Components;

/// <summary>Groups rendered Markdown blocks by overlapping source chunk ranges.</summary>
public sealed class RAGChunkMarkdownRenderer : MoMarkdownRenderer
{
    private string? _activeChunkKey;
    private IReadOnlyList<ChunkHighlight> _orderedChunks = [];

    [Inject]
    public IStringLocalizer<AIResource> L { get; set; } = null!;

    /// <summary>Ranges in the original Markdown source, using exclusive end offsets.</summary>
    [Parameter]
    public IReadOnlyList<ChunkHighlight> Chunks { get; set; } = [];

    /// <summary>Index of the search result chunk to distinguish from other overlapping ranges.</summary>
    [Parameter]
    public int? MatchedChunkIndex { get; set; }

    protected override void RenderMarkdownRoot(RenderTreeBuilder builder, ContainerBlock container)
    {
        _orderedChunks = Chunks.OrderBy(chunk => chunk.Start)
            .ThenBy(chunk => chunk.End)
            .ThenBy(chunk => chunk.Index)
            .ToArray();
        _activeChunkKey = null;
        base.RenderMarkdownRoot(builder, container);
    }

    protected override void RenderChildBlocks(RenderTreeBuilder builder, ContainerBlock container, Typo bodyTypo)
    {
        var inheritedChunkKey = _activeChunkKey;

        for (var index = 0; index < container.Count;)
        {
            var chunks = GetEffectiveChunks(container[index]);
            var key = GetTargetWrapperKey(chunks, inheritedChunkKey);
            builder.OpenRegion(0);
            if (key is null)
            {
                RenderBlock(builder, container[index++], bodyTypo);
            }
            else
            {
                OpenChunkWrapper(builder, chunks, key);
                _activeChunkKey = key;
                builder.OpenRegion(7);
                do
                {
                    RenderBlock(builder, container[index++], bodyTypo);
                }
                while (index < container.Count && BuildChunkKey(GetEffectiveChunks(container[index])) == key);
                builder.CloseRegion();
                builder.CloseElement();
                _activeChunkKey = inheritedChunkKey;
            }
            builder.CloseRegion();
        }
    }

    private IReadOnlyList<ChunkHighlight> GetEffectiveChunks(Block block)
    {
        return block switch
        {
            HeadingBlock heading when heading.Inline is null => [],
            ParagraphBlock paragraph when paragraph.Inline is null => [],
            ListBlock list => TryGetUniformChunks(list, out var listChunks) ? listChunks : [],
            QuoteBlock quote => TryGetUniformChunks(quote, out var quoteChunks) ? quoteChunks : [],
            _ => GetOverlappingChunks(block)
        };
    }

    private bool TryGetUniformChunks(Block block, out IReadOnlyList<ChunkHighlight> chunks)
    {
        if (block is ListBlock or QuoteBlock or ListItemBlock)
            return TryGetUniformContainerChunks((ContainerBlock)block, out chunks);

        chunks = GetEffectiveChunks(block);
        return true;
    }

    private bool TryGetUniformContainerChunks(ContainerBlock container, out IReadOnlyList<ChunkHighlight> chunks)
    {
        chunks = [];
        string? uniformChunkKey = null;

        for (var i = 0; i < container.Count; i++)
        {
            if (!TryGetUniformChunks(container[i], out var childChunks))
            {
                chunks = [];
                return false;
            }

            var childChunkKey = BuildChunkKey(childChunks);
            if (uniformChunkKey is null)
            {
                uniformChunkKey = childChunkKey;
                chunks = childChunks;
                continue;
            }

            if (!string.Equals(uniformChunkKey, childChunkKey, StringComparison.Ordinal))
            {
                chunks = [];
                return false;
            }
        }

        return true;
    }

    private void OpenChunkWrapper(RenderTreeBuilder builder, IReadOnlyList<ChunkHighlight> chunks, string chunkKey)
    {
        var metadata = BuildChunkMetadata(chunks);
        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "class", BuildChunkClass(chunks));
        builder.AddAttribute(2, "data-rag-chunk", "true");
        builder.AddAttribute(3, "data-rag-chunk-ids", chunkKey);
        builder.AddAttribute(4, "data-rag-chunk-label", metadata);
        builder.AddAttribute(5, "title", metadata);
        if (ContainsMatchedChunk(chunks))
            builder.AddAttribute(6, "data-rag-chunk-target", "true");
    }

    private IReadOnlyList<ChunkHighlight> GetOverlappingChunks(MarkdownObject markdownObject)
    {
        if (_orderedChunks.Count == 0)
        {
            return [];
        }

        var span = markdownObject.Span;
        if (span.Start < 0 || span.End < span.Start)
        {
            return [];
        }

        var spanEndExclusive = span.End + 1;
        return _orderedChunks
            .Where(chunk => chunk.Start < spanEndExclusive && chunk.End > span.Start)
            .ToList();
    }

    private bool ContainsMatchedChunk(IReadOnlyList<ChunkHighlight> chunks)
        => MatchedChunkIndex.HasValue && chunks.Any(chunk => chunk.Index == MatchedChunkIndex.Value);

    private string BuildChunkClass(IReadOnlyList<ChunkHighlight> chunks)
    {
        var classes = new List<string> { "rag-chunk", "rag-chunk--block" };

        if (chunks.Count > 1)
        {
            classes.Add("rag-chunk--overlap");
        }

        if (ContainsMatchedChunk(chunks))
        {
            classes.Add("rag-chunk--matched");
        }

        return string.Join(" ", classes);
    }

    private string BuildChunkMetadata(IReadOnlyList<ChunkHighlight> chunks)
    {
        var chunkLabel = chunks.Count == 1
            ? L["RAG:ChunkViewer:ChunkNumber", chunks[0].Index].Value
            : L["RAG:ChunkViewer:ChunkNumbers", string.Join(", ", chunks.Select(chunk => chunk.Index))].Value;

        var sections = chunks
            .Select(chunk => chunk.Section)
            .Where(section => !string.IsNullOrWhiteSpace(section))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (sections.Count > 0)
        {
            chunkLabel = $"{chunkLabel} · {L["RAG:ChunkViewer:Section", string.Join(" / ", sections)]}";
        }

        if (ContainsMatchedChunk(chunks))
        {
            chunkLabel = $"{chunkLabel} · {L["RAG:ChunkViewer:MatchedBadge"]}";
        }

        return chunkLabel;
    }

    private static string? GetTargetWrapperKey(IReadOnlyList<ChunkHighlight> chunks, string? inheritedChunkKey)
    {
        if (chunks.Count == 0)
        {
            return null;
        }

        var chunkKey = BuildChunkKey(chunks);
        return string.Equals(chunkKey, inheritedChunkKey, StringComparison.Ordinal)
            ? null
            : chunkKey;
    }

    private static string BuildChunkKey(IReadOnlyList<ChunkHighlight> chunks)
        => chunks.Count == 0
            ? string.Empty
            : string.Join(",", chunks.Select(chunk => chunk.Index));

}
