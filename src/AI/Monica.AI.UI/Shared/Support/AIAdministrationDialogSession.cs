using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Monica.AI.UI.Shared.Components;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Shared.Support;

/// <summary>
/// Owns a single decision and the editor's registered business work for one administration page.
/// The scoped dialog outlet handles rendering and component disposal.
/// </summary>
internal sealed class AIAdministrationDialogSession(MoDialogs dialogs) : IAsyncDisposable
{
    private readonly OperationLifetime _lifetime = new();
    private bool _opening;

    internal async Task<MoDialogOutcome?> ShowAsync<T>(string title, Dictionary<string, object?> parameters, MoDialogOptions? options = null)
        where T : IComponent
    {
        if (_lifetime.IsRetired || _opening) return null;
        _opening = true;
        try
        {
            return await _lifetime.RunAsync(token => WaitAsync(
                dialogs.Open<T>(title, parameters, options ?? new() { Width = "58rem" }), token));
        }
        catch (OperationCanceledException) when (_lifetime.IsRetired) { return null; }
        finally { _opening = false; }
    }

    internal static async Task<MoDialogOutcome> WaitAsync(MoDialogSession session, CancellationToken token)
    {
        using var cancellation = token.Register(session.Cancel);
        var decision = await session.Completion;
        await session.Retirement;
        return decision;
    }

    internal async Task<bool> ConfirmAsync(string title, string description, string confirmText, bool compact = false) =>
        await ShowAsync<AIAdministrationConfirmation>(title, new()
        {
            [nameof(AIAdministrationConfirmation.Title)] = title,
            [nameof(AIAdministrationConfirmation.Description)] = description,
            [nameof(AIAdministrationConfirmation.ConfirmText)] = confirmText,
            [nameof(AIAdministrationConfirmation.Compact)] = compact
        }, new() { Width = compact ? "30rem" : "36rem" }) is { Accepted: true, Value: true };

    public ValueTask DisposeAsync() => _lifetime.RetireAsync();
}
