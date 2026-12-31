using Microsoft.Extensions.DependencyInjection;
using Monica.AI.Assistant.UI;
using Monica.AI.Assistant.UI.Conversation;
using Monica.UI.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;
using Monica.AI.Chat.Models;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Configuration.Facades;
using Monica.AI.Configuration.Models;
using Monica.AI.Facades;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.AgentCapabilities.State;
using Monica.AI.UI.Chat.Components;
using Monica.Core.Results;
using Monica.UI.Authorization;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Chat.State;
using Monica.AI.UI.Chat.Support;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Pages;

/// <summary>The conversation workbench, owning one cancellable page-state lifetime.</summary>
public partial class ChatPage : IAsyncDisposable
{
    [Inject] public required ChatPageStateFactory StateFactory { get; set; }
    [Inject] public required IStringLocalizer<AIResource> L { get; set; }
    [Inject] private IJSRuntime JS { get; set; } = null!;
    [Inject] private IPageAccess PageAccess { get; set; } = null!;
    [Inject] private IServiceProvider Services { get; set; } = null!;
    private AssistantContext? _assistant;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private AIConfigurationFacade Configuration { get; set; } = null!;
    [Inject] private AgentCapabilityFacade Capabilities { get; set; } = null!;
    [Inject] private McpFacade Mcp { get; set; } = null!;
    [Inject] private MoNotifications Notices { get; set; } = null!;
    [Inject] private AIWorkspaceProbeJournal Observations { get; set; } = null!;
    [SupplyParameterFromQuery(Name = "q")] private string? SessionFilter { get; set; }
    [SupplyParameterFromQuery(Name = "session")] private string? SessionInUrl { get; set; }
    [SupplyParameterFromQuery(Name = "view")] private string? ViewInUrl { get; set; }
    [SupplyParameterFromQuery(Name = "step")] private string? StepInUrl { get; set; }
    [SupplyParameterFromQuery(Name = "inspect")] private string? InspectInUrl { get; set; }
    [SupplyParameterFromQuery(Name = "timeline")] private string? TimelineMode { get; set; }
    [SupplyParameterFromQuery(Name = "turns")] private string? TurnMode { get; set; }
    [SupplyParameterFromQuery(Name = "calls")] private string? CallMode { get; set; }
    [SupplyParameterFromQuery(Name = "trajectoryQ")] private string? TrajectoryQuery { get; set; }
    [SupplyParameterFromQuery(Name = "tab")] private string? TabInUrl { get; set; }

    private readonly OperationLifetime _inspectionLifetime = new();
    private AgentCapabilityAdministrationState? _capabilityState;
    private ChatContainer? _chatBody;
    private bool _settingsPending;
    private AIConfigurationSnapshot? _providerSnapshot;
    private string? _inspectionError;
    private (string Location, string Id)? _initialSession;
    private string? _lastSessionUrl;
    private string? _lastInspectUrl;
    private bool _loadingEvidence;
    private bool _canManageProviders;
    private bool IsTrajectory => ViewInUrl == "trajectory";
    private bool IsModelEvidence => InspectInUrl?.StartsWith("model:", StringComparison.OrdinalIgnoreCase) == true;
    private int EvidenceTab => TabInUrl switch { "tools" => 1, "resources" when CapabilityEvidence?.Kind == AgentCapabilityKind.Skill => 2, _ => 0 };
    private AgentCapabilityEntryInfo? CapabilityEvidence => _capabilityState?.Entries.FirstOrDefault(entry =>
        string.Equals(entry.Key, InspectInUrl, StringComparison.OrdinalIgnoreCase));

    private ChatPageState PageState { get; set; } = null!;
    private bool _sessionDrawerOpen;
    private bool _compactHistory = true;
    private bool _wideHistoryOpen = true;
    private ChatWorkbenchLayout _layout = new(0, 0, 0, false);
    private ChatLayoutInteropSession? _layoutSession;
    private ElementReference _shellElement;
    private ElementReference _mainElement;
    private bool _archiveOpen;
    private bool _disposed;
    private Task _renderTask = Task.CompletedTask;

    protected override async Task OnInitializedAsync()
    {
        _assistant = Services.GetService<AssistantContext>();
        var entry = Navigation.Uri;
        PageState = StateFactory.Create();
        PageState.StateChanged += OnStateChanged;
        await PageState.InitializeAsync();
        if (!_disposed && SessionInUrl is null && Navigation.Uri == entry && PageState.CurrentSessionId is { } current)
            _initialSession = (entry, current);
        if (!_disposed) _canManageProviders = await PageAccess.IsAuthorizedAsync<ProviderManagePage>(_inspectionLifetime.Token);
    }
    private void OnStateChanged()
    {
        if (!_disposed) _renderTask = InvokeAsync(() =>
        {
            if (_disposed) return;
            if (!PageState.IsHistoryLoading && SessionInUrl is null && PageState.CurrentSessionId is { } id)
                _initialSession = (Navigation.Uri, id);
            StateHasChanged();
        });
    }
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && !_disposed)
        {
            _layoutSession = new ChatLayoutInteropSession(JS, OnLayoutChangedAsync);
            await _layoutSession.InitializeAsync(_shellElement, _mainElement);
        }
    }

    private Task OnLayoutChangedAsync(ChatWorkbenchLayout layout) => InvokeAsync(() =>
    {
        if (_disposed) return;
        var compact = layout.OwnerWidth <= 900;
        if (!_layout.IsObserved || compact != _compactHistory)
        {
            if (_layout.IsObserved && !_compactHistory) _wideHistoryOpen = _sessionDrawerOpen;
            _compactHistory = compact;
            _sessionDrawerOpen = !compact && _wideHistoryOpen;
        }
        _layout = layout;
        StateHasChanged();
    });

    private void SetSessionDrawerOpen(bool open)
    {
        _sessionDrawerOpen = open;
        if (!_compactHistory) _wideHistoryOpen = open;
    }

    private void ToggleSessionDrawer() => SetSessionDrawerOpen(!_sessionDrawerOpen);
    private void CloseSessionDrawer() => SetSessionDrawerOpen(false);

    private async Task CreateSessionAsync()
    {
        var previousSession = PageState.CurrentSessionId;
        await PageState.CreateNewSessionAsync();
        if (PageState.CurrentSessionId is not { } current || current == previousSession) return;
        Navigate(("session", current), ("step", null), ("inspect", null), ("tab", null));
        if (_compactHistory) CloseSessionDrawer();
    }

    private async Task ArchiveSessionAsync(string sessionId)
    {
        await PageState.ArchiveSessionAsync(sessionId);
        if (!_disposed && SessionInUrl == sessionId && PageState.CurrentSessionId != sessionId)
            Replace(("session", PageState.CurrentSessionId), ("step", null), ("inspect", null), ("tab", null));
    }

    private async Task SelectSessionAsync(string sessionId)
    {
        await PageState.SelectSessionAsync(sessionId);
        if (PageState.CurrentSessionId != sessionId) return;
        Navigate(("session", sessionId), ("step", null), ("inspect", null), ("tab", null));
        if (_compactHistory) CloseSessionDrawer();
    }
    protected override async Task OnParametersSetAsync()
    {
        if (_disposed) return;
        if (_initialSession is { } entry && Navigation.Uri != entry.Location) _initialSession = null;
        if (_lastSessionUrl != SessionInUrl)
        {
            _lastSessionUrl = SessionInUrl;
            if (SessionInUrl is { } requested && requested != PageState.CurrentSessionId && PageState.Sessions.Any(item => item.SessionId == requested))
                await PageState.SelectSessionAsync(requested);
            if (!_disposed && SessionInUrl == _lastSessionUrl && SessionInUrl is not null && SessionInUrl != PageState.CurrentSessionId)
            {
                Replace(("session", PageState.CurrentSessionId), ("step", null), ("inspect", null), ("tab", null));
                return;
            }
        }
        if (!string.IsNullOrWhiteSpace(InspectInUrl) && InspectInUrl != _lastInspectUrl)
        {
            _lastInspectUrl = InspectInUrl;
            await LoadEvidenceAsync();
        }
        else if (string.IsNullOrWhiteSpace(InspectInUrl)) _lastInspectUrl = null;
    }

    private async Task LoadEvidenceAsync()
    {
        var marker = InspectInUrl;
        var modelEvidence = IsModelEvidence;
        _loadingEvidence = true;
        _inspectionError = null;
        try
        {
            var previous = _capabilityState;
            _capabilityState = null;
            if (previous is not null) await previous.DisposeAsync();
            if (_disposed || marker != InspectInUrl) return;

            var skill = marker?.StartsWith("skill:", StringComparison.OrdinalIgnoreCase) == true;
            var accessToken = _inspectionLifetime.Token;
            var allowed = modelEvidence ? await PageAccess.IsAuthorizedAsync<ProviderManagePage>(accessToken)
                : skill ? await PageAccess.IsAuthorizedAsync<SkillManagePage>(accessToken)
                : await PageAccess.IsAuthorizedAsync<McpManagePage>(accessToken);
            if (_disposed || marker != InspectInUrl) return;
            if (!allowed)
            {
                _inspectionError = L["Workspace:RecordMissing"];
                return;
            }
            if (modelEvidence)
            {
                await _inspectionLifetime.RunAsync(async token =>
                {
                    var result = await Configuration.GetAsync(token);
                    if (_disposed || marker != InspectInUrl) return;
                    if (result.IsSuccess()) _providerSnapshot = result.Data;
                    else _inspectionError = result.Message ?? L["Error:Generic"].Value;
                });
            }
            else
            {
                _capabilityState = new(Capabilities, Mcp, L, Observations, skill ? AgentCapabilityKind.Skill : AgentCapabilityKind.Mcp);
                await _capabilityState.LoadAsync();
            }
        }
        catch (OperationCanceledException) when (_disposed) { }
        finally { if (!_disposed && marker == InspectInUrl) _loadingEvidence = false; }
    }

    private void ChangeSessionFilter(string value) => Replace(("q", string.IsNullOrWhiteSpace(value) ? null : value));
    private void UpdateView(bool trajectory) => Navigate(("view", trajectory ? "trajectory" : null));
    private void InspectStep(ChatExecutionStep step) => Navigate(("step", $"step:{step.Id}"), ("inspect", null), ("tab", null));
    private void InspectSystem(string stepId) => Navigate(("step", $"system:{stepId}"), ("inspect", null), ("tab", null));
    private void SelectTrajectoryRecord(string? id) => Navigate(("step", id), ("tab", null));
    private void SetTrajectoryTab(string? tab) => Replace(("tab", tab));
    private void InspectReference(string key) => Navigate(("inspect", key), ("step", null), ("tab", null));
    private void InspectModel((string Provider, string Model) model) => InspectReference($"model:{model.Provider}::{model.Model}");
    private void LocateInTrajectory() => Navigate(("view", "trajectory"), ("trajectoryQ", null), ("calls", null));
    private void DismissEvidence() => Replace(("inspect", null), ("step", null), ("tab", null));
    private void SetEvidenceTab(int value) => Replace(("tab", value switch
    {
        1 => "tools",
        2 => CapabilityEvidence?.Kind == AgentCapabilityKind.Skill ? "resources" : "connection",
        _ => null
    }));
    private async Task OpenSettingsAsync()
    {
        if (_disposed || _settingsPending || PageState.IsInputBlocked || _chatBody is not { } chat) return;
        _settingsPending = true;
        try { await chat.OpenSettingsAsync(); }
        finally { _settingsPending = false; }
    }

    private void Navigate(params (string Key, object? Value)[] values) => Navigation.NavigateTo(Route(values));
    private void Replace(params (string Key, object? Value)[] values) => Navigation.NavigateTo(Route(values), replace: true);
    private string Route((string Key, object? Value)[] values) => Navigation.GetUriWithQueryParameters(values.ToDictionary(item => item.Key, item => item.Value));

    private async Task SetChatEntryAsync(AgentCapabilityEntryInfo entry, bool enabled)
    {
        if (_disposed || _capabilityState is not { IsBusy: false } state) return;
        var outcome = await state.SetEntryEnabledAsync(entry, enabled);
        if (_disposed || state.IsRetired) return;
        if (!outcome.Persisted)
        {
            Notices.Publish(outcome.Error ?? L["Error:Generic"].Value, MoNoticeKind.Error);
            return;
        }

        Notices.Publish(outcome.Warning ?? L["Common:Success"].Value,
            outcome.Warning is null ? MoNoticeKind.Success : MoNoticeKind.Warning);
        if (outcome.Status != CapabilityMutationStatus.PersistedButRefreshFailed)
            await PageState.RefreshCapabilityCandidatesAsync();
    }

    private async Task ReloadCapabilityEvidenceAsync()
    {
        if (!_disposed && _capabilityState is { IsBusy: false } state && await state.ReloadAsync())
            await PageState.RefreshCapabilityCandidatesAsync();
    }

    private async Task ProbeChatMcpAsync(McpCapabilityEntry entry)
    {
        if (_capabilityState is not { } state) return;
        await state.TestMcpAsync(entry);
        if (!_disposed && !state.IsRetired && entry.Key.Equals(InspectInUrl, StringComparison.OrdinalIgnoreCase)
            && state.Probe(entry.Key) is not null) SetEvidenceTab(2);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        PageState.StateChanged -= OnStateChanged;
        try
        {
            if (_layoutSession is not null) await _layoutSession.DisposeAsync();
        }
        finally
        {
            try { await Task.WhenAll(PageState.DisposeAsync().AsTask(), _capabilityState?.DisposeAsync().AsTask() ?? Task.CompletedTask, _inspectionLifetime.RetireAsync().AsTask()); }
            finally { await _renderTask; }
        }
    }
}
