using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;
using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.Markdown.UI.UIMarkdown.State;

/// <summary>Owns one viewer dialog at a time and drains its registered work before returning the decision.</summary>
/// <remarks>The scoped dialog service is borrowed. Retiring this visit only cancels its own session.</remarks>
internal sealed class MarkdownViewerDialogSession(MoDialogs dialogs, Func<Task> prepare) : IAsyncDisposable
{
    private readonly OperationLifetime _lifetime = new();
    private int _opening;

    internal async Task<MoDialogOutcome?> ShowAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(
        string title, IDictionary<string, object?> parameters) where T : IComponent
    {
        if (Interlocked.CompareExchange(ref _opening, 1, 0) != 0) return null;
        MoDialogOutcome? decision = null;
        try
        {
            if (_lifetime.TryRunAsync(async token =>
            {
                token.ThrowIfCancellationRequested();
                await prepare();
                token.ThrowIfCancellationRequested();
                var session = dialogs.Open<T>(title, parameters);
                await using var cancellation = token.Register(session.Cancel);
                decision = await session.Completion;
                await session.Retirement;
            }, out var operation))
            {
                try { await operation; }
                catch (OperationCanceledException) when (_lifetime.IsRetired) { }
            }

            return decision;
        }
        finally { Volatile.Write(ref _opening, 0); }
    }

    public ValueTask DisposeAsync() => _lifetime.RetireAsync();
}
