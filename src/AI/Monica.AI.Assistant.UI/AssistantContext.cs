using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Monica.AI.Chat.Models;
using Monica.AI.Chat.Services;
using Monica.AI.Models;
using Monica.AI.Services.Support;
using Monica.Modules;
using Monica.UI.Routing;

namespace Monica.AI.Assistant.UI;

/// <summary>The circuit owns the dispatcher. A tool invocation scope must never resolve its own NavigationManager.</summary>
internal sealed class AssistantContext(UIDestinationNavigator destinations, NavigationManager navigation,
    IOptions<ModuleAIAssistantOption> options) : IChatTurnContextSource
{
    internal static readonly AIChatRuntimeContextKey<AssistantTurn> TURN = new("assistant.turn");
    internal Func<Func<Task>, Task>? Dispatch { get; set; }
    internal Action? Minimize { get; set; }
    internal bool FollowPage { get; set; } = true;
    internal UIPageContext? Pinned { get; set; }
    internal UIPageContext? Current => Pinned ?? (FollowPage ? destinations.Current : null);

    public ValueTask<AIChatRuntimeContext> CaptureAsync(ChatSession session, AIChatRuntimeContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Dispatch is null) return ValueTask.FromResult(context);
        var snapshot = Current;
        var turn = new AssistantTurn(this, session, snapshot, navigation.Uri);
        return ValueTask.FromResult(context.Set(TURN, turn)
            .Set(ChatToolHints.Domain, snapshot?.Destination.Replace("page.", "").Split('.', '/')[0] ?? ""));
    }

    internal async Task<T> InvokeAsync<T>(Func<Task<T>> action)
    {
        var dispatch = Dispatch ?? throw new InvalidOperationException("The original document is no longer available.");
        T result = default!;
        await dispatch(async () => { result = await action(); });
        return result;
    }

    internal async Task<object> SearchAsync(string keyword, CancellationToken ct)
    {
        var targets = await destinations.ListAsync(ct);
        return targets.Where(d => d.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
            d.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
            d.Description?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true)
            .Take(20).Select(d => new { d.Id, d.Title, d.Description,
                Parameters = d.Parameters is null ? (JsonElement?)null : Microsoft.Extensions.AI.AIJsonUtilities.CreateJsonSchema(d.Parameters) })
            .ToArray();
    }

    internal async Task<ChatDestinationLink> LinkAsync(AssistantTurn turn, string destination, JsonElement parameters,
        bool open, bool cite, long? sequence, CancellationToken ct)
    {
        var target = await destinations.FindAsync(destination, ct) ?? throw new InvalidOperationException("Unavailable destination.");
        _ = target.Build(parameters);
        var source = cite ? AssistantObservation.Find(turn.Session.ExecutionSteps, target.Id, parameters, options.Value.Observations, sequence)
            ?? throw new InvalidOperationException("No matching successful observation. Use an ordinary link or query the object first.") : null;
        NavigationOutcome? outcome = null;
        if (open)
        {
            if (navigation.Uri != turn.Origin) outcome = NavigationOutcome.Cancelled;
            else if (destinations.CrossesDocument(target)) outcome = NavigationOutcome.CrossDocument;
            else
            {
                Minimize?.Invoke();
                outcome = await destinations.OpenAsync(target.Id, parameters, ct);
            }
        }
        return new(target.Id, parameters.GetRawText(), target.Title, source?.Id, outcome?.ToString());
    }
}

internal sealed record AssistantTurn(AssistantContext Bridge, ChatSession Session, UIPageContext? Page, string Origin);
