using System.Text.Json;
using Monica.AI.Chat.Models;

namespace Monica.AI.Assistant.UI;

/// <summary>Matches a destination to a known result shape from a particular native tool.
/// The predicate receives redacted tool output and validated destination parameters.
/// It must verify all identity fields on the same object.</summary>
public sealed record AssistantObservation(string Destination, string Tool, Func<JsonElement, JsonElement, bool> Matches)
{
    private static readonly AssistantObservation[] DEFAULTS =
    [
        new("jobs.executions", "jobs_get_execution", (result, args) => Equal(Data(result), args, "instanceId")),
        new("jobs.executions", "jobs_run_recurring_now", (result, args) => Equal(Data(result), args, "instanceId")),
        new("jobs.executions", "jobs_query_executions", (result, args) =>
            Rows(Property(Data(result), "items")).Any(row => Equal(row, args, "instanceId"))),
        new("discovery.replicas", "discovery_read", (result, args) =>
            Rows(Property(Data(result), "runs")).Any(row => Equal(row, args, "appId") &&
                Guid.TryParse(Property(row, "runId").ToString(), out var actual) &&
                Guid.TryParse(Property(args, "runId").ToString(), out var requested) && actual == requested)),
        new("runtime.instances", "runtime_capture_resources", (result, args) =>
            Rows(Data(result)).Any(row => Equal(row, args, "instanceId") && Equal(row, args, "registrationId"))),
        new("configuration.history", "configuration_get_group_history", (result, args) =>
            Rows(Data(result)).Any(row => Equal(row, args, "mutationGroupId", "groupId"))),
        new("configuration.state", "configuration_get_definition_state", (result, args) => MatchState(Data(result), args)),
        new("configuration.state", "configuration_get_definition_states", (result, args) =>
            Rows(Data(result)).Any(state => MatchState(state, args))),
        new("configuration.state", "configuration_get_definitions", (result, args) =>
            Property(args, "path").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined &&
            Rows(Data(result)).Any(row => Equal(row, args, "definitionKey")))
    ];

    internal static ChatExecutionStep? Find(IEnumerable<ChatExecutionStep> steps, string destination, JsonElement parameters,
        IEnumerable<AssistantObservation> custom, long? sequence)
    {
        var rules = custom.Concat(DEFAULTS).Where(rule => rule.Destination == destination).ToArray();
        foreach (var step in steps.Reverse())
        {
            if (step.Status != ChatExecutionStatus.Completed || step.Tool is not { Result: { } result } tool ||
                sequence.HasValue && sequence != step.Sequence) continue;
            var rule = Array.Find(rules, r => r.Tool == tool.Name);
            if (rule is null) continue;
            try
            {
                using var json = JsonDocument.Parse(result);
                if (rule.Matches(json.RootElement, parameters)) return step;
            }
            catch (JsonException) { /* Plain text or truncated inspector output cannot establish an identity. */ }
        }
        return null;
    }

    private static bool MatchState(JsonElement state, JsonElement args) =>
        Equal(Property(state, "definition"), args, "definitionKey") &&
        (Property(args, "path").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
            Rows(Property(state, "effectiveValues")).Any(value =>
                Equal(value, args, "logicalPath", "path") || Equal(value, args, "configurationPath", "path")));

    private static bool Equal(JsonElement row, JsonElement args, string name, string? parameter = null) =>
        Property(row, name) is { ValueKind: JsonValueKind.String } field &&
        Property(args, parameter ?? name) is { ValueKind: JsonValueKind.String } key &&
        !string.IsNullOrWhiteSpace(key.GetString()) && field.GetString() == key.GetString();

    private static IEnumerable<JsonElement> Rows(JsonElement data) =>
        data.ValueKind == JsonValueKind.Array ? data.EnumerateArray() : [];

    private static JsonElement Data(JsonElement result) => Property(result, "data");

    private static JsonElement Property(JsonElement obj, string name)
    {
        if (obj.ValueKind == JsonValueKind.Object)
            foreach (var property in obj.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return default;
    }
}
