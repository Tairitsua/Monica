using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.Core.Results;
using Monica.Modules;
using Monica.UI.Routing;

namespace Monica.AI.Assistant.UI;

/// <summary>Document-level launcher. Only a user action opens the history store or contacts a model.</summary>
public partial class MoAssistant
{
    [Inject] private AssistantContext Bridge { get; set; } = null!;
    private readonly CancellationTokenSource _lifetime = new();
    private ElementReference _input;
    private bool _enabled, _expanded, _wide, _loading, _hasWorkbench, _copied, _focus, _disposed;
    private string _draft = "";
    private string? _error;
    private ChatSession? Session => Runner.ActiveSession ?? Workspace.CurrentSession;
    private bool Busy => Runner.IsRunning || _loading || Workspace.HasLoadFailure || Workspace.IsConflicted;
    private bool InWorkbench => Navigation.ToBaseRelativePath(Navigation.Uri).Split('?', '#')[0].Trim('/') ==
        WorkbenchRoutes.AIChat.Trim('/');
    private string Progress => Runner.ActiveSession?.ActiveTurn?.Steps.LastOrDefault()?.Tool?.Name ?? L["Assistant:Thinking"].Value;
    private string? Error => Workspace.IsConflicted || Workspace.HasLoadFailure ? L["Assistant:Conflict"] : _error ?? Runner.Error;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && (await Permissions.AuthorizeAsync(AIPermissions.Chat, ct: _lifetime.Token)).IsAllowed && !_disposed)
        {
            _enabled = true;
            Bridge.Dispatch = InvokeAsync;
            Bridge.Minimize = Collapse;
            Runner.Changed += Refresh;
            Workspace.StateChanged += Refresh;
            Destinations.Changed += Refresh;
            StateHasChanged();
        }
        if (_focus && _expanded && !_loading && !InWorkbench)
        {
            _focus = false;
            try { await _input.FocusAsync(preventScroll: true); }
            catch (JSDisconnectedException) { }
        }
    }

    private void Refresh()
    {
        if (!_disposed) _ = InvokeAsync(StateHasChanged);
    }

    private async Task OpenAsync()
    {
        _expanded = _loading = _focus = true;
        try
        {
            await Workspace.InitializeAsync(_lifetime.Token);
            _hasWorkbench = await Access.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.AIChat, _lifetime.Token);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) { _error = ex.Message; }
        finally { _loading = false; }
    }

    private async Task NewAsync(bool resetContext = true)
    {
        if (Busy) return;
        _loading = true;
        _draft = "";
        try
        {
            var options = Options.Value;
            var result = await Chat.CreateSessionAsync(options.ProviderId, options.ModelName, options.SystemPrompt,
                title: L["Assistant:New"], ct: _lifetime.Token);
            if (result.IsFailure() || result.Data is not { } session) { _error = result.WithoutData().Message; return; }
            await Workspace.AddSessionAsync(session, _lifetime.Token);
            if (resetContext) Bridge.Pinned = null;
            Runner.Error = _error = null;
            _focus = true;
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) { _error = ex.Message; }
        finally { _loading = false; }
    }

    private async Task SendAsync()
    {
        if (Busy || string.IsNullOrWhiteSpace(_draft)) return;
        var message = _draft.Trim();
        if (Session is null) await NewAsync(resetContext: false);
        if (Busy || Session is not { } session) { _draft = message; return; }
        _draft = "";
        _error = null;
        _copied = false;
        await Runner.RunAsync(async ct =>
        {
            if (session.Turns.Count == 0) await Chat.RenameAsync(session, message[..Math.Min(message.Length, 60)]);
            await Runner.StartStreamAsync(session, Chat.SendMessageStreamingAsync(session, ChatUserInput.FromText(message), ct), ct);
        });
    }

    private void Collapse() { _expanded = false; Refresh(); }
    private void Prefill(string key) { _draft = L[key]; _focus = true; }
    private void TogglePin() => Bridge.Pinned = Bridge.Pinned is null ? Destinations.Current : null;
    private void IgnorePage() { Bridge.Pinned = null; Bridge.FollowPage = false; }
    private void KeyDown(KeyboardEventArgs args) { if (args.Key == "Escape") Collapse(); }

    private void FullChat()
    {
        if (Session is not { } session) return;
        if (Bridge.Pinned is null && Bridge.FollowPage) Bridge.Pinned = Destinations.Current;
        Navigation.NavigateTo(UIDestination.Query(WorkbenchRoutes.AIChat, ("session", session.SessionId)));
    }

    private async Task CopyAsync()
    {
        if (Session is not { } session) return;
        try
        {
            await JS.InvokeVoidAsync("navigator.clipboard.writeText", _lifetime.Token, InvestigationBrief.Format(session));
            _copied = true;
        }
        catch (JSException) { _error = L["Assistant:CopyError"]; }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
        Runner.Changed -= Refresh;
        Workspace.StateChanged -= Refresh;
        Destinations.Changed -= Refresh;
        Bridge.Dispatch = null;
        Bridge.Minimize = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
