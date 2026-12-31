using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using Monica.AI.Assistant.UI.Conversation;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.Modules;
using Monica.UI.Routing;

namespace Monica.AI.Assistant.UI;

/// <summary>Single document launcher. A user gesture opens history and mounts the shared conversation.</summary>
public partial class MoAssistant
{
    [Inject] private AssistantContext Bridge { get; set; } = null!;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _enabled, _expanded, _wide, _loading, _hasWorkbench, _copied, _disposed;
    private long _focus;
    private bool _focusLauncher;
    private ElementReference _launcher;
    private IJSObjectReference? _behavior;
    private string? _error;
    private string? _previousReplyId, _unreadReplyId;
    private bool _running;
    private ChatSession? Session => Runner.ActiveSession ?? Workspace.CurrentSession;
    private bool Busy => State.Busy || _loading;
    private bool InWorkbench => Navigation.ToBaseRelativePath(Navigation.Uri).Split('?', '#')[0].Trim('/')
        .Equals(WorkbenchRoutes.AIChat.Trim('/'), StringComparison.OrdinalIgnoreCase);
    private string Progress => Runner.ActiveSession?.ActiveTurn?.Steps.LastOrDefault()?.Tool?.Name ?? L["Assistant:Thinking"].Value;
    private string? CompletedReplyId => Session?.Turns.LastOrDefault() is
        { Status: ChatExecutionStatus.Completed, AssistantMessage: { } message } ? message.Id : null;
    private string LauncherState => Runner.PendingApproval is not null ? "approval" : Runner.IsRunning ? "working"
        : _unreadReplyId is not null && _unreadReplyId == CompletedReplyId ? "unread" : "idle";
    private string LaunchLabel => LauncherState switch
    {
        "approval" when !Host.HasDock => L["Assistant:Pending"],
        "approval" => $"{L["Assistant:Title"]} · {L["Assistant:Pending"]}",
        "working" when Host.HasDock => $"{L["Assistant:Title"]} · {L["Assistant:Thinking"]}",
        "unread" => $"{L["Assistant:Title"]} · {L["Assistant:Unread"]}",
        _ => L["Assistant:Title"]
    };
    private string WorkbenchUrl => UIDestination.Query(WorkbenchRoutes.AIChat, ("session", Session?.SessionId));
    private string? Error => Workspace.IsConflicted || Workspace.HasLoadFailure ? L["Assistant:Conflict"]
        : _error ?? Runner.Error ?? (State.Model is null ? L["Assistant:ModelUnavailable"].Value : null);
    private ChatSessionDefaults Defaults => new(Options.Value.ProviderId, Options.Value.ModelName,
        Options.Value.SystemPrompt, L["Assistant:New"]);
    private IReadOnlyList<string> Starters => State.Draft.Resolve(Destinations.Current) is not null
        ? [L["Assistant:Explain"], L["Assistant:Find"]] : [L["Assistant:Find"]];

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusLauncher && !_disposed && !_expanded && !Host.HasDock && !InWorkbench)
        {
            _focusLauncher = false;
            try { await _launcher.FocusAsync(preventScroll: true); }
            catch (JSDisconnectedException) { }
        }
        if (!firstRender || !(await Permissions.AuthorizeAsync(AIPermissions.Chat, ct: _lifetime.Token)).IsAllowed || _disposed) return;
        _enabled = true;
        Bridge.Dispatch = InvokeAsync;
        Bridge.RevealTarget = RevealAsync;
        Runner.Changed += RunnerChanged;
        Workspace.StateChanged += Refresh;
        State.Changed += Refresh;
        Destinations.Changed += Refresh;
        Navigation.LocationChanged += LocationChanged;
        Host.Register(L["Assistant:Title"], PrepareAsync);
        Host.Changed += Refresh;
        StateHasChanged();
        try
        {
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import", _lifetime.Token,
                "./_content/Monica.AI.Assistant.UI/MoAssistant.razor.js");
            _behavior = await module.InvokeAsync<IJSObjectReference>("connect", _lifetime.Token);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (JSDisconnectedException) { }
    }

    private async Task RevealAsync()
    {
        if (!_expanded || InWorkbench || _behavior is null || _disposed) return;
        try { await _behavior.InvokeVoidAsync("reveal", _lifetime.Token); }
        catch (OperationCanceledException) when (_disposed) { }
        catch (JSDisconnectedException) { }
    }

    private void LocationChanged(object? sender, LocationChangedEventArgs args)
    {
        Host.SetOpen(_expanded && !InWorkbench);
        if (InWorkbench) _unreadReplyId = null;
        else Bridge.ReturnUrl = null;
        Refresh();
    }

    private void RunnerChanged()
    {
        // Compare only at request boundaries. Loading history, compaction and cancelled turns are not new replies.
        if (Host.HasDock && _running != Runner.IsRunning)
        {
            _running = Runner.IsRunning;
            var reply = CompletedReplyId;
            if (_running) _previousReplyId = reply;
            else if (!_expanded && !InWorkbench && reply != _previousReplyId) _unreadReplyId = reply;
        }
        Refresh();
    }

    private void Refresh()
    {
        if (!_disposed) _ = InvokeAsync(StateHasChanged);
    }

    private void Dismiss() => Runner.Error = _error = null;

    private async Task ToggleAsync()
    {
        if (_expanded) Collapse();
        else await OpenAsync();
    }

    private async Task OpenAsync()
    {
        if (_loading) return;
        _unreadReplyId = null;
        _expanded = _loading = true;
        _focus++;
        Host.SetOpen(true);
        try
        {
            await State.InitializeAsync(Defaults, followPage: true, _lifetime.Token);
            _hasWorkbench = await Access.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.AIChat, _lifetime.Token);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) { _error = ex.Message; }
        finally { _loading = false; }
    }

    private Task PrepareAsync(UIPageContext page, string text) => InvokeAsync(async () =>
    {
        if (_disposed || InWorkbench) return;
        if (!_expanded) await OpenAsync();
        if (_disposed || State.Blocked) return;
        State.Draft.Stage(new(text, page));
        _focus++;
        StateHasChanged();
    });

    private async Task NewAsync()
    {
        if (Busy) return;
        Dismiss();
        if (await State.NewAsync(Defaults, followPage: true, _lifetime.Token) is null || _disposed) return;
        _copied = false;
        _focus++;
    }

    private void Collapse()
    {
        if (State.IsUploading) return;
        if (_running) _previousReplyId = CompletedReplyId;
        _expanded = false;
        _focusLauncher = !Host.HasDock;
        Host.SetOpen(false);
    }

    private void FullChat()
    {
        if (State.IsUploading || !_hasWorkbench) return;
        var draft = State.Draft;
        if (draft.Mode == PageMode.Follow) draft.SetPage(Destinations.Current);
        Bridge.ReturnUrl = Navigation.Uri;
        Navigation.NavigateTo(WorkbenchUrl);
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
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        Runner.Changed -= RunnerChanged;
        Workspace.StateChanged -= Refresh;
        State.Changed -= Refresh;
        Destinations.Changed -= Refresh;
        Navigation.LocationChanged -= LocationChanged;
        Host.Changed -= Refresh;
        if (_enabled) Host.Register("", null);
        Bridge.Dispatch = null;
        Bridge.RevealTarget = null;
        _lifetime.Cancel();
        try
        {
            if (_behavior is null) return;
            await _behavior.InvokeVoidAsync("dispose");
            await _behavior.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
        finally { _lifetime.Dispose(); }
    }
}
