using System.Text.Json;
using Monica.AI.Chat.Models;

namespace Monica.AI.UI.UIChat.Support;

/// <summary>Recorded system context and cache observations at one point in a conversation.</summary>
public sealed record TrajectorySystemEvidence(
    TrajectorySystemFrame Current,
    TrajectorySystemFrame? Previous = null,
    double? BeforeCache = null,
    double? ChangedCache = null,
    double? LaterCache = null);

/// <summary>Effective instructions and ordered tool schemas recorded on one actual model request.</summary>
public sealed record TrajectorySystemFrame(string? Prompt, IReadOnlyList<ChatToolSchema> Tools)
{
    internal bool SameAs(TrajectorySystemFrame other) => Prompt == other.Prompt
        && Tools.SequenceEqual(other.Tools, ToolSchemaComparer.Instance);

    internal static bool SameTool(ChatToolSchema left, ChatToolSchema right) =>
        left.Name == right.Name && left.Description == right.Description
        && (left.Parameters is { } old ? right.Parameters is { } updated && JsonElement.DeepEquals(old, updated) : right.Parameters is null);

    internal sealed class ToolSchemaComparer : IEqualityComparer<ChatToolSchema>
    {
        internal static ToolSchemaComparer Instance { get; } = new();
        public bool Equals(ChatToolSchema? x, ChatToolSchema? y) => x is null ? y is null : y is not null && SameTool(x, y);
        public int GetHashCode(ChatToolSchema obj) => StringComparer.Ordinal.GetHashCode(obj.Name);
    }
}
