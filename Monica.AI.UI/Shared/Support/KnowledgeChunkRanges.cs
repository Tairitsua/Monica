using Monica.AI.RAG.Models;

namespace Monica.AI.UI.Shared.Support;

internal static class KnowledgeChunkRanges
{
    internal static List<(int Start, int End)> FindOverlaps(IReadOnlyList<ChunkHighlight> chunks)
    {
        var end = 0;
        var overlaps = new List<(int Start, int End)>();
        foreach (var chunk in chunks.OrderBy(chunk => chunk.Start))
        {
            if (chunk.Start < end)
            {
                var overlapEnd = Math.Min(chunk.End, end);
                if (overlaps.Count > 0 && overlaps[^1].End >= chunk.Start)
                {
                    var last = overlaps[^1];
                    overlaps[^1] = (last.Start, Math.Max(last.End, overlapEnd));
                }
                else
                {
                    overlaps.Add((chunk.Start, overlapEnd));
                }
            }
            end = Math.Max(end, chunk.End);
        }
        return overlaps;
    }
}
