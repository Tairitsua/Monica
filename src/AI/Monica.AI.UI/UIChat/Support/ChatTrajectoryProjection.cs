using System.Text;
using Monica.AI.Chat.Models;
using Monica.AI.Models;

namespace Monica.AI.UI.UIChat.Support;

internal enum TrajectoryRole { System, User, Assistant, Tool, Context }

/// <summary>A display record retains its original message or execution step for inspection.</summary>
internal sealed record TrajectoryRecord(
    string Id, string? GroupId, TrajectoryRole Role, string Preview, string SearchText,
    DateTimeOffset? StartedAt, ChatExecutionStep? Step = null, ChatMessageSnapshot? Message = null,
    string? HeadingKey = null, TrajectorySystemEvidence? SystemEvidence = null,
    string? SystemRecordId = null, ChatToolSchema? ToolSchema = null)
{
    internal string RoleKey => Role switch
    {
        TrajectoryRole.System => "Workbench:TrajectoryRoleSystem",
        TrajectoryRole.User => "Workbench:TrajectoryRoleUser",
        TrajectoryRole.Assistant when Step?.Request is not null => "Workspace:TrajectoryRoleModel",
        TrajectoryRole.Assistant => "Workbench:TrajectoryRoleAssistant",
        TrajectoryRole.Tool => "Workbench:TrajectoryRoleTool",
        _ => "Workbench:TrajectoryRoleContext"
    };
    internal string RoleClass => Role.ToString().ToLowerInvariant();
    internal bool IsFailure => Step?.Status == ChatExecutionStatus.Failed || Message?.Kind == AIChatMessageKind.Error;
    internal int Lane => Role == TrajectoryRole.Tool ? 2 : Role == TrajectoryRole.Assistant ? 1 : 0;
    internal string? ToolName => Step?.Tool?.Name;
    internal string? Arguments => Step?.Tool?.Arguments;
    internal string? Result => Step?.Tool?.Result ?? Step?.Error;
}

internal sealed record TrajectoryGroup(string Id, int? TurnNumber, IReadOnlyList<TrajectoryRecord> Records)
{
    internal int ModelCalls => Records.Count(record => record.Step?.Request is not null);
    internal int ToolCalls => Records.Count(record => record.Step?.Tool is not null);
}

internal sealed record TrajectoryLedgerRow(TrajectoryGroup? Group, TrajectoryRecord? Record);

internal sealed record TrajectoryTurnSource(string Id, ChatMessageSnapshot User, ChatMessageSnapshot? Assistant,
    IReadOnlyList<ChatMessageSnapshot> Errors);

/// <summary>Projects the original transcript and authoritative execution ledger into a conversation log.</summary>
internal sealed class ChatTrajectoryProjection
{
    internal IReadOnlyList<TrajectoryRecord> Records { get; private init; } = [];
    internal IReadOnlyList<TrajectoryGroup> Groups { get; private init; } = [];
    internal int TurnCount { get; private init; }
    internal int ModelCalls => Records.Count(record => record.Step?.Request is not null);
    internal int ToolCalls => Records.Count(record => record.Step?.Tool is not null);
    internal DateTimeOffset? Origin { get; private init; }
    internal double ExtentSeconds { get; private init; }
    internal TimeSpan? RecordedDuration { get; private init; }

    internal static ChatTrajectoryProjection Create(ChatSession session, DateTimeOffset now)
        => Create(session.Turns.Select(turn => new TrajectoryTurnSource(turn.Id, Capture(turn.UserMessage),
            turn.AssistantMessage is { } assistant ? Capture(assistant) : null, turn.ErrorMessages.Select(Capture).ToArray())).ToArray(),
            session.ExecutionSteps, session.SystemPrompt, now);

    internal static ChatTrajectoryProjection Create(IReadOnlyList<TrajectoryTurnSource> turns,
        IReadOnlyList<ChatExecutionStep> steps, string? configuredPrompt, DateTimeOffset now)
    {
        var records = new List<TrajectoryRecord>();
        var groups = new List<TrajectoryGroup>();
        var requests = steps.Where(step => step.Request is { IsCompaction: false }).OrderBy(step => step.Sequence).ToArray();
        var updates = ReadSystemChanges(requests);
        if (requests.FirstOrDefault() is { Request: { } initial } initialStep)
        {
            var frame = ReadFrame(initial);
            records.Add(SystemRecord("system:initial", null, frame.Prompt ?? "", initialStep.StartedAt,
                "Workbench:InitialSystemPrompt", new(frame)));
        }
        else if (!string.IsNullOrWhiteSpace(configuredPrompt))
        {
            records.Add(SystemRecord("system:configured", null, configuredPrompt, null, "Workbench:ConfiguredSystemPrompt",
                new(new(configuredPrompt, []))));
        }

        var stepsByTurn = steps.ToLookup(step => step.TurnId);
        var sources = turns.Select((turn, index) => new GroupSource(turn.Id, index + 1, turn.User.CreatedAt, turn,
                stepsByTurn[turn.Id].ToArray()))
            .Concat(steps.Where(step => step.TurnId is null).Select(step => new GroupSource(step.Id, null, step.StartedAt, null, [step])))
            .OrderBy(group => group.StartedAt).ToArray();
        var activeSystemRecordId = "system:initial";
        var systemRecords = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in requests)
        {
            if (updates.ContainsKey(step.Id)) activeSystemRecordId = $"system:{step.Id}";
            systemRecords.Add(step.Id, activeSystemRecordId);
        }

        foreach (var source in sources)
        {
            var entries = new List<TrajectoryRecord>();
            if (source.Turn is { } turn)
            {
                entries.Add(MessageRecord(turn.User, source.Id, TrajectoryRole.User));
                if (source.Steps.FirstOrDefault(step => step.Request is { IsCompaction: false }) is { Request: { } firstRequest } firstStep)
                {
                    var timestamp = firstStep.StartedAt;
                    if (firstRequest.KnowledgeBaseIds.Count > 0)
                    {
                        entries.Add(ContextRecord($"context:{firstStep.Id}:knowledge", source.Id, "Workspace:RecordedKnowledgeScope",
                            string.Join(", ", firstRequest.KnowledgeBaseIds), timestamp));
                    }
                    if (!string.IsNullOrWhiteSpace(firstRequest.Instructions))
                    {
                        var context = firstRequest.Messages.Where(message => message.Role == AIChatRole.System)
                            .Select(message => PartsText(message.Parts))
                            .Where(value => !string.IsNullOrWhiteSpace(value) && !string.Equals(value, firstRequest.Instructions, StringComparison.Ordinal))
                            .Distinct(StringComparer.Ordinal);
                        entries.AddRange(context.Select((text, index) => ContextRecord($"context:{firstStep.Id}:{index}", source.Id,
                            "Workspace:RecordedContext", text, timestamp)));
                    }
                }
            }
            var turnRequests = new List<ChatModelRequest>();
            foreach (var step in source.Steps.OrderBy(step => step.Sequence))
            {
                if (updates.TryGetValue(step.Id, out var update))
                {
                    entries.Add(SystemRecord($"system:{step.Id}", source.Id, update.Current.Prompt ?? "", step.StartedAt,
                        "Workspace:SystemUpdate", update));
                }

                var record = StepRecord(step, source.Id);
                if (step.Request is { IsCompaction: false } request)
                {
                    turnRequests.Add(request);
                    record = record with { SystemRecordId = systemRecords[step.Id] };
                }
                else if (step.Tool is { } tool)
                {
                    record = record with { ToolSchema = CapturedSchema(tool, turnRequests) };
                }
                entries.Add(record);
            }
            if (source.Turn is { Assistant: { Parts.Count: > 0 } assistant }
                && !source.Steps.Any(step => step.Request is { IsCompaction: false }))
                entries.Add(MessageRecord(assistant, source.Id, TrajectoryRole.Assistant));
            if (source.Turn is { } errors)
                entries.AddRange(errors.Errors.Select(error => MessageRecord(error, source.Id, TrajectoryRole.Assistant)));
            if (entries.Count == 0) continue;
            groups.Add(new TrajectoryGroup(source.Id, source.TurnNumber, entries));
            records.AddRange(entries);
        }

        var timestamps = records.Where(record => record.StartedAt.HasValue).Select(record => record.StartedAt!.Value).ToArray();
        var origin = timestamps.Length == 0 ? (DateTimeOffset?)null : timestamps.Min();
        var latest = records.Select(record => End(record, now) ?? record.StartedAt).OfType<DateTimeOffset>().DefaultIfEmpty(origin ?? now).Max();
        return new ChatTrajectoryProjection
        {
            Records = records, Groups = groups, TurnCount = turns.Count, Origin = origin,
            ExtentSeconds = origin is { } start ? Math.Max(1, (latest - start).TotalSeconds) : 1,
            RecordedDuration = MeasureDuration(steps)
        };
    }

    internal List<TrajectoryLedgerRow> Rows(string? query, IReadOnlySet<string> folded, bool hideCalls = false)
    {
        var hasQuery = !string.IsNullOrWhiteSpace(query);
        bool Matches(TrajectoryRecord record) => (!hideCalls || record.Step?.Kind is not (ChatExecutionStepKind.ModelRequest or ChatExecutionStepKind.Tool))
            && (!hasQuery || record.SearchText.Contains(query!, StringComparison.OrdinalIgnoreCase));
        var rows = Records.Where(record => record.GroupId is null && Matches(record)).Select(record => new TrajectoryLedgerRow(null, record)).ToList();
        foreach (var group in Groups)
        {
            var matches = group.Records.Where(Matches).ToArray();
            if (matches.Length == 0) continue;
            rows.Add(new TrajectoryLedgerRow(group, null));
            if (hasQuery || !folded.Contains(group.Id)) rows.AddRange(matches.Select(record => new TrajectoryLedgerRow(null, record)));
        }
        return rows;
    }

    internal static DateTimeOffset? End(TrajectoryRecord record, DateTimeOffset now)
        => record.Step?.CompletedAt ?? (record.Step is { Status: ChatExecutionStatus.Running } ? now : null);

    internal static string Condense(string? value, int maximumLength = 220)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var result = new StringBuilder(Math.Min(value.Length, maximumLength));
        var spaced = false;
        foreach (var character in value)
        {
            if (char.IsWhiteSpace(character)) { spaced = result.Length > 0; continue; }
            if (spaced) result.Append(' ');
            spaced = false;
            result.Append(character);
            if (result.Length >= maximumLength) return result.ToString() + "…";
        }
        return result.ToString();
    }

    private static TrajectoryRecord SystemRecord(string id, string? group, string prompt, DateTimeOffset? time, string heading, TrajectorySystemEvidence evidence)
        => new(id, group, TrajectoryRole.System, Condense(prompt), $"System {prompt} {string.Join(' ', evidence.Current.Tools.Select(tool => tool.Name))}", time,
            Message: new ChatMessageSnapshot { Id = id, Role = AIChatRole.System, Parts = [ChatContentPart.FromText(prompt)] }, HeadingKey: heading, SystemEvidence: evidence);

    private static TrajectoryRecord ContextRecord(string id, string group, string label, string text, DateTimeOffset timestamp)
        => new(id, group, TrajectoryRole.Context, Condense(text), $"context {text}", timestamp,
            Message: new ChatMessageSnapshot { Id = id, Role = AIChatRole.System, Parts = [ChatContentPart.FromText(text)] },
            HeadingKey: label);

    private static TrajectoryRecord MessageRecord(ChatMessageSnapshot message, string group, TrajectoryRole role)
    {
        var text = PartsText(message.Parts);
        return new TrajectoryRecord($"message:{message.Id}", group, role, Condense(text), $"{role} {text}", message.CreatedAt,
            Message: message, HeadingKey: message.Kind == AIChatMessageKind.Error ? "Chat:Error:Title" : null);
    }

    private static TrajectoryRecord StepRecord(ChatExecutionStep step, string group)
    {
        var role = step.Kind switch { ChatExecutionStepKind.Tool => TrajectoryRole.Tool,
            ChatExecutionStepKind.Compaction => TrajectoryRole.Context, _ => TrajectoryRole.Assistant };
        var content = step.Request is { } request ? PartsText(request.Output)
            : step.Tool is { } tool ? $"{tool.Name} {tool.Arguments} → {tool.Result ?? step.Error}"
            : step.Compaction?.Summary ?? step.Compaction?.Reason;
        var text = string.IsNullOrWhiteSpace(content) ? step.Error : content;
        return new TrajectoryRecord($"step:{step.Id}", group, role, Condense(text),
            $"{role} {ChatExecutionPresentation.SearchText(step)} {text}", step.StartedAt, Step: step,
            HeadingKey: step.Request?.IsCompaction == true ? "Workbench:SummaryRequest" : step.Kind == ChatExecutionStepKind.Compaction ? "Workbench:Compaction" : null);
    }

    private static ChatToolSchema? CapturedSchema(ChatToolExecution tool, List<ChatModelRequest> turnRequests)
    {
        // Older turns may only have the tool step and the last provider request preceding it.
        var request = turnRequests.LastOrDefault(candidate => candidate.Output.Any(part =>
            part.Kind == ChatContentKind.ToolCall && part.CallId == tool.CallId && part.ToolName == tool.Name))
            ?? turnRequests.LastOrDefault();
        return request?.Tools.FirstOrDefault(schema => schema.Name == tool.Name);
    }

    private static string PartsText(IEnumerable<ChatContentPart> parts) => string.Join(' ', parts.Select(part =>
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

    private static TrajectorySystemFrame ReadFrame(ChatModelRequest request) => new(SystemPrompt(request), request.Tools);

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

    private static ChatMessageSnapshot Capture(AIChatMessage message) => new()
    {
        Id = message.Id, Role = message.Role, Kind = message.Kind, Parts = message.Parts,
        CreatedAt = message.CreatedAt, ProviderId = message.ProviderId, ModelName = message.ModelName
    };

    private static TimeSpan? MeasureDuration(IReadOnlyList<ChatExecutionStep> steps)
    {
        var ranges = steps.Where(step => step.CompletedAt.HasValue)
            .Select(step => (Start: step.StartedAt, End: step.CompletedAt!.Value)).OrderBy(range => range.Start).ToArray();
        if (ranges.Length == 0) return null;
        var start = ranges[0].Start;
        var end = ranges[0].End;
        var ticks = 0L;
        foreach (var range in ranges.Skip(1))
        {
            if (range.Start > end) { ticks += Math.Max(0, (end - start).Ticks); start = range.Start; end = range.End; }
            else if (range.End > end) end = range.End;
        }
        return TimeSpan.FromTicks(ticks + Math.Max(0, (end - start).Ticks));
    }

    private sealed record GroupSource(string Id, int? TurnNumber, DateTimeOffset StartedAt, TrajectoryTurnSource? Turn,
        IReadOnlyList<ChatExecutionStep> Steps);
}
