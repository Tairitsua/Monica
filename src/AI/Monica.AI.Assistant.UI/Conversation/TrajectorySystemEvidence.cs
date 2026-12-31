using System.Text.Json;
using Monica.AI.Models;
using Monica.AI.Chat.Models;

namespace Monica.AI.Assistant.UI.Conversation;

/// <summary>Recorded system context and cache observations at one point in a conversation.</summary>
public sealed record TrajectorySystemEvidence(
    TrajectorySystemFrame Current,
    TrajectorySystemFrame? Previous = null,
    double? BeforeCache = null,
    double? ChangedCache = null,
    double? LaterCache = null)
{
    internal static string PartsText(IEnumerable<ChatContentPart> parts) => string.Join(' ', parts.Select(part =>
        part.Attachment?.FileName ?? part.Text ?? (part.Kind == ChatContentKind.ToolCall ? $"{part.ToolName} {part.Data}" : part.Data?.ToString())));

    internal static IReadOnlyDictionary<string, TrajectorySystemEvidence> ReadSystemChanges(IEnumerable<ChatExecutionStep> steps)
    {
        var requests = steps.Where(step => step.Request is { IsCompaction: false }).OrderBy(step => step.Sequence).ToArray();
        var frames = requests.Select(step => ReadFrame(step.Request!)).ToArray();
        var updates = new Dictionary<string, TrajectorySystemEvidence>(StringComparer.Ordinal);
        for (var index = 1; index < requests.Length; index++)
        {
            if (frames[index].SameAs(frames[index - 1])) continue;
            var current = requests[index].Request!;
            var prior = requests[index - 1].Request!;
            double? later = null;
            for (var next = index + 1; next < requests.Length && frames[next].SameAs(frames[index]); next++)
            {
                var candidate = requests[next].Request!;
                if (SameModel(current, candidate) && candidate.Usage?.CachedInputRatio is { } observed)
                {
                    later = observed;
                    break;
                }
            }
            updates.Add(requests[index].Id, new(frames[index], frames[index - 1],
                SameModel(current, prior) ? prior.Usage?.CachedInputRatio : null, current.Usage?.CachedInputRatio, later));
        }
        return updates;
    }

    internal static TrajectorySystemFrame ReadFrame(ChatModelRequest request) => new(SystemPrompt(request), request.Tools);

    private static string? SystemPrompt(ChatModelRequest request)
    {
        // Contributors can supply instructions through options or actual system-role messages.
        // Both are request evidence; current session preferences are never substituted for a past request.
        var parts = new[] { request.Instructions }.Concat(request.Messages
            .Where(message => message.Role == AIChatRole.System).Select(message => PartsText(message.Parts)))
            .Where(text => !string.IsNullOrWhiteSpace(text)).Distinct(StringComparer.Ordinal);
        var prompt = string.Join("\n\n", parts);
        return prompt.Length == 0 ? null : prompt;
    }

    private static bool SameModel(ChatModelRequest left, ChatModelRequest right) => left.ProviderId == right.ProviderId && left.ModelName == right.ModelName;
}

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
