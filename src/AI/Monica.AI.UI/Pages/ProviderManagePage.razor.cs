using Monica.AI.Assistant.UI.Conversation;
using Monica.AI.Chat.Services;
using Microsoft.AspNetCore.Components;
using Monica.AI.Chat.Models;
using Monica.AI.Configuration.Models;
using Monica.AI.Facades;
using Monica.AI.Models;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.Chat.State;
using Monica.AI.UI.Chat.Support;
using Monica.UI.Authorization;
using Monica.UI.Routing;
using Monica.AI.UI.Provider.Components;
using Monica.AI.UI.Provider.State;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Visual;

namespace Monica.AI.UI.Pages;

/// <summary>Host-wide provider and model inventory, configuration, and evidence.</summary>
public partial class ProviderManagePage
{

    [Inject] private AIWorkspaceProbeJournal Observations { get; set; } = null!;
    [SupplyParameterFromQuery(Name = "provider")] private string? ProviderId { get; set; }
    [SupplyParameterFromQuery(Name = "q")] private string? Query { get; set; }
    [SupplyParameterFromQuery(Name = "kind")] private string? Kind { get; set; }
    [SupplyParameterFromQuery(Name = "inspect")] private string? Inspect { get; set; }

    [Inject] private ProviderFacade ProviderCatalog { get; set; } = null!;
    [Inject] private IPageAccess PageAccess { get; set; } = null!;
    [Inject] private ChatSessionWorkspace Chats { get; set; } = null!;
    [Inject] private ChatPageStateFactory ChatFactory { get; set; } = null!;
    private AIConfigurationSnapshot? _routedSnapshot;
    private AIProviderInfo? _preferred;
    private bool _chatAllowed;
    private bool _matching;
    private bool _switching;
    private string? _matchError;
    private readonly CancellationTokenSource _lifetime = new();
    private ChatModelMatch _match;
    [Inject] private ChatSurfaceState Surface { get; set; } = null!;
    private ConversationDraft? _matchedDraft;
    private ChatSession? _conversation;

    private ProviderAdministrationState State = null!;
    private AIAdministrationDialogSession _dialogs = null!;
    private IReadOnlyList<AIProviderSettings> Providers => State.Snapshot.Providers
        .OrderBy(provider => Role(provider) switch { MoVisualRole.Success => 0, MoVisualRole.Error => 1, _ => 2 })
        .ThenByDescending(provider => provider.Configuration.IsDefault).ToArray();
    private AIProviderSettings? Focused => Providers.FirstOrDefault(item => Same(item.Configuration.ProviderId, ProviderId));
    private bool IsModelInspection => Inspect?.StartsWith("model:", StringComparison.OrdinalIgnoreCase) == true;
    private AIProviderSettings? InspectedProvider => IsModelInspection
        ? ModelRows.FirstOrDefault(row => Same(Inspect, ModelKey(row.Provider, row.Model)))?.Provider
        : Providers.FirstOrDefault(provider => Same(Inspect, ProviderKey(provider)));
    private AIModelConfiguration? InspectedModel => IsModelInspection
        ? InspectedProvider?.Configuration.Models.FirstOrDefault(model => Same(Inspect, ModelKey(InspectedProvider!, model))) : null;
    private IReadOnlyList<ModelRow> ModelRows => Providers.SelectMany(provider => provider.Configuration.Models.Select(model => new ModelRow(provider, model))).ToArray();
    private IReadOnlyList<ModelRow> FilterModels(IReadOnlyList<ModelRow> rows, AIProviderSettings? focused)
    {
        var kind = _matching ? AIModelKind.Chat : Enum.TryParse<AIModelKind>(Kind, out var selected) ? selected : (AIModelKind?)null;
        return rows.Where(row => (focused is null || row.Provider == focused)
            && (kind is null || row.Model.Kind == kind)
            && (string.IsNullOrWhiteSpace(Query) || Matches(row.Model.ModelName) || Matches(row.Model.DisplayName)
                || Matches(row.Provider.Configuration.ProviderId) || Matches(DisplayName(row.Provider.Configuration))
                || Matches(row.Model.Description))).ToArray();
    }

    protected override async Task OnInitializedAsync()
    {
        State = new(Configuration, L, Observations);
        _dialogs = new(Dialogs);
        _chatAllowed = await PageAccess.IsAuthorizedAsync<ChatPage>(_lifetime.Token);
        await RefreshAsync();
    }

    private Task RefreshAsync() => State.RefreshAsync();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!State.HasLoaded || ReferenceEquals(_routedSnapshot, State.Snapshot)) return;
        var snapshot = _routedSnapshot = State.Snapshot;
        var providers = await ProviderCatalog.GetProvidersAsync();
        if (State.IsRetired || !ReferenceEquals(snapshot, State.Snapshot)) return;
        _preferred = ChatProviderResolver.GetPreferredChatProvider(providers.Data ?? []);
        StateHasChanged();
    }

    private async Task ToggleMatchAsync()
    {
        if (_switching || !_chatAllowed) return;
        _matchError = null;
        if (_matching) { _matching = false; return; }
        _switching = true;
        try
        {
            await Chats.InitializeAsync(_lifetime.Token);
            CaptureMatch();
            _matching = true;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _switching = false; }
    }

    private void CaptureMatch()
    {
        _conversation = Chats.CurrentSession;
        _matchedDraft = Surface.ExistingDraft;
        _match = ChatModelMatch.Create(_conversation?.ContextUsage, _conversation?.Settings.MaxOutputTokens,
            _conversation?.Settings.ContextWindow, _matchedDraft?.Text ?? string.Empty, _matchedDraft?.Attachments ?? []);
    }

    private async Task ApplyModelAsync(AIProviderSettings provider, AIModelConfiguration model)
    {
        if (!_matching || _switching || !IsReady(provider) || _match.Issue(model) is not null || IsInvalid(model)) return;
        _switching = true;
        _matchError = null;
        try
        {
            if (!await PageAccess.IsAuthorizedAsync<ChatPage>(_lifetime.Token)) return;
            await using var chat = ChatFactory.Create();
            await chat.InitializeAsync();
            if (_lifetime.IsCancellationRequested) return;
            // The dock may have changed the selection or its model requirements while the table was open.
            var displayed = (_conversation, _match);
            CaptureMatch();
            if (displayed != (_conversation, _match))
            {
                _matchError = L["Match:Changed"];
                return;
            }
            await chat.SelectModelAsync((provider.Configuration.ProviderId, model.ModelName));
            if (_lifetime.IsCancellationRequested) return;
            if (chat.CurrentSession != _conversation || !Same(chat.CurrentModelName, model.ModelName) ||
                !Same(chat.CurrentProviderId, provider.Configuration.ProviderId))
                _matchError = chat.ErrorMessage ?? L["Match:Changed"];
            else Navigation.NavigateTo(ChatHref);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _switching = false; }
    }

    private string ChatHref => WorkbenchRoutes.AIChat.TrimStart('/') +
        (_conversation is null ? "" : "?session=" + Uri.EscapeDataString(_conversation.SessionId));

    private static string Percent(int? value, int scale) => FormattableString.Invariant($"{Math.Clamp((value ?? 0) / (double)scale, 0, 1):0.###%}");

    private bool ShowProvider(AIProviderSettings provider, AIProviderSettings? focused)
    {
        return (focused is null || focused == provider) && !_matching && Kind is null && provider.Configuration.Models.Count == 0 &&
            (string.IsNullOrWhiteSpace(Query) || Matches(DisplayName(provider.Configuration)) || Matches(provider.Configuration.ProviderId));
    }
    private void OnSearch(ChangeEventArgs args) => Navigation.NavigateTo(Route(("q", Normalize(args.Value))), replace: true);
    private void DismissInspection() => Navigation.NavigateTo(Route(("inspect", null), ("tab", null)), replace: true);
    private string Route(params (string Key, object? Value)[] values) => Navigation.GetUriWithQueryParameters(values.ToDictionary(item => item.Key, item => item.Value));
    private string FocusHref(AIProviderSettings provider) => Route(("provider", provider.Configuration.ProviderId));
    private string InspectHref(AIProviderSettings provider, AIModelConfiguration? model = null) => Route(
        ("inspect", model is null ? ProviderKey(provider) : ModelKey(provider, model)), ("tab", null));
    private static string ProviderKey(AIProviderSettings provider) => $"provider:{provider.Configuration.ProviderId}";
    private static string ModelKey(AIProviderSettings provider, AIModelConfiguration model) => $"model:{provider.Configuration.ProviderId}::{model.ModelName}";
    private static string? Normalize(object? value) => string.IsNullOrWhiteSpace(value?.ToString()) ? null : value.ToString()!.Trim();
    private bool Matches(string? value) => value?.Contains(Query!, StringComparison.OrdinalIgnoreCase) == true;

    private Task EditProviderAsync(AIProviderSettings? provider)
    {
        if (State.IsBusy || State.IsRetired) return Task.CompletedTask;
        var capture = State.Capture(provider);
        return _dialogs.ShowAsync<ProviderConfigurationDialog>(L[provider is null ? "Settings:AddProvider" : "Settings:EditProvider"], new()
        {
            [nameof(ProviderConfigurationDialog.Provider)] = provider,
            [nameof(ProviderConfigurationDialog.OnSave)] = (Func<ProviderConfigurationEdit, CancellationToken, Task<string?>>)(async (edit, token) =>
            {
                var error = await State.SaveProviderAsync(capture, edit, token);
                if (!State.IsRetired) await InvokeAsync(StateHasChanged);
                return error;
            }),
            [nameof(ProviderConfigurationDialog.OnDiscover)] = (Func<ProviderConfigurationEdit, CancellationToken, Task<Result<IReadOnlyList<AIModelConfiguration>>>>)((draft, token) =>
                Configuration.DiscoverDraftModelsAsync(draft.Configuration, draft.ApiKey, provider?.HasApiKey == true && !draft.ClearApiKey, token))
        });
    }

    private Task EditModelAsync(AIProviderSettings provider, AIModelConfiguration? model)
    {
        if (State.IsBusy || State.IsRetired) return Task.CompletedTask;
        var capture = State.Capture(provider);
        async Task<string?> Save(AIModelConfiguration draft, CancellationToken token)
        {
            var error = await State.SaveModelAsync(capture, model, draft, token);
            if (!State.IsRetired)
            {
                if (error is null && model is not null && !Same(model.ModelName, draft.ModelName) && Same(Inspect, ModelKey(provider, model)))
                    Navigation.NavigateTo(InspectHref(provider, draft), replace: true);
                await InvokeAsync(StateHasChanged);
            }
            return error;
        }
        return _dialogs.ShowAsync<ModelConfigurationDialog>(L[model is null ? "Settings:AddModel" : "Settings:EditModel"], new()
        {
            [nameof(ModelConfigurationDialog.Model)] = model,
            [nameof(ModelConfigurationDialog.ProviderType)] = provider.Configuration.ProviderType,
            [nameof(ModelConfigurationDialog.ProviderName)] = DisplayName(provider.Configuration),
            [nameof(ModelConfigurationDialog.OnSave)] = (Func<AIModelConfiguration, Task<string?>>)(draft => Save(draft, CancellationToken.None)),
            [nameof(ModelConfigurationDialog.OnSaveWithCancellation)] = (Func<AIModelConfiguration, CancellationToken, Task<string?>>)Save,
            [nameof(ModelConfigurationDialog.OnDiscover)] = (Func<CancellationToken, Task<Result<IReadOnlyList<AIModelConfiguration>>>>)(token => Configuration.DiscoverModelsAsync(provider.Configuration.ProviderId, token))
        });
    }

    private Task DiscoverAsync(AIProviderSettings provider)
    {
        if (State.IsBusy || State.IsRetired || !provider.Configuration.Enabled) return Task.CompletedTask;
        var capture = State.Capture(provider);
        return _dialogs.ShowAsync<DiscoverModelsDialog>(L["Workspace:DiscoverModels"], new()
        {
            [nameof(DiscoverModelsDialog.Configured)] = provider.Configuration.Models,
            [nameof(DiscoverModelsDialog.Discover)] = (Func<CancellationToken, Task<Result<IReadOnlyList<AIModelConfiguration>>>>)(token => Configuration.DiscoverModelsAsync(provider.Configuration.ProviderId, token)),
            [nameof(DiscoverModelsDialog.Save)] = (Func<IReadOnlyList<AIModelConfiguration>, CancellationToken, Task<string?>>)(async (models, token) =>
            {
                var error = await State.SaveModelListAsync(capture, models, token);
                if (!State.IsRetired) await InvokeAsync(StateHasChanged);
                return error;
            })
        });
    }

    private async Task TestAsync(AIProviderSettings provider, AIModelConfiguration? model)
    {
        if (State.IsBusy || State.IsRetired) return;
        var capture = State.Capture(provider);
        if (model is not null && !await _dialogs.ConfirmAsync(L["Workspace:TestUsesTokens"], L["Workspace:InferenceConfirm", model.ModelName], L["Workspace:TestUsesTokens"])) return;
        await State.TestAsync(capture, model);
        if (!State.IsRetired && model is not null)
            Navigation.NavigateTo(Route(("inspect", ModelKey(provider, model)), ("tab", null)));
    }

    private Task ToggleProviderAsync(AIProviderSettings provider) => SaveSettingsAsync(provider, provider.Configuration with { Enabled = !provider.Configuration.Enabled });
    private Task SetDefaultAsync(AIProviderSettings provider, AIModelConfiguration model) => SaveSettingsAsync(provider, provider.Configuration with { DefaultModel = model.ModelName });
    private Task SaveSettingsAsync(AIProviderSettings provider, AIProviderConfiguration configuration) =>
        State.SaveProviderAsync(State.Capture(provider), new(configuration, null, false));

    private async Task ResetOrRemoveAsync(AIProviderSettings provider, bool reset)
    {
        var capture = State.Capture(provider);
        if (await _dialogs.ConfirmAsync(L[reset ? "Settings:ResetOverride" : "Settings:DeleteProvider"],
            L[reset ? "Administration:ResetConfirm" : "Administration:DeleteProviderConfirm", DisplayName(provider.Configuration)],
            L[reset ? "Settings:ResetOverride" : "Common:Delete"]) && await State.ResetOrRemoveAsync(capture, reset) is null && !reset)
            Navigation.NavigateTo(Route(("provider", Same(ProviderId, provider.Configuration.ProviderId) ? null : ProviderId), ("inspect", null), ("tab", null)), replace: true);
    }

    private async Task DeleteModelAsync(AIProviderSettings provider, AIModelConfiguration model)
    {
        var capture = State.Capture(provider);
        if (!await _dialogs.ConfirmAsync(L["Administration:DeleteModel"], L["Administration:DeleteModelConfirm", model.ModelName], L["Common:Delete"])) return;
        if (await State.SaveModelListAsync(capture, provider.Configuration.Models.Where(item => item != model).ToArray(), CancellationToken.None) is null
            && Same(Inspect, ModelKey(provider, model))) DismissInspection();
    }

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private static bool IsReady(AIProviderSettings provider) => provider.Configuration.Enabled && provider.ValidationErrors.Count == 0;
    private static bool IsExplicitDefault(AIProviderSettings provider, AIModelConfiguration model) => Same(provider.Configuration.DefaultModel, model.ModelName);
    private static bool IsInvalid(AIModelConfiguration model) => model.ContextWindow is <= 0 || model.MaxOutputTokens is <= 0
        || model.MaxOutputTokens is { } output && output >= (model.ContextWindow ?? ChatContextCapacity.DefaultTokens);
    private static bool UsesFallback(AIModelConfiguration model) => model.Kind == AIModelKind.Chat && model.ContextWindow is null;
    private static string DisplayName(AIProviderConfiguration provider) => string.IsNullOrWhiteSpace(provider.DisplayName) ? provider.ProviderId : provider.DisplayName;
    private string Source(AIProviderSettings provider) => L[provider.IsCodeDefined ? provider.HasOverride ? "Settings:CodeOverride" : "Settings:CodeDefaults" : "Settings:Persisted"];
    private string ProviderStatus(AIProviderSettings provider) => L[provider.ValidationErrors.Count > 0 ? "Administration:InvalidConfiguration" : IsReady(provider) ? "Workspace:Ready" : "Administration:ConfigOff"];
    private static MoVisualRole Role(AIProviderSettings provider) => provider.ValidationErrors.Count > 0 ? MoVisualRole.Error : IsReady(provider) ? MoVisualRole.Success : MoVisualRole.Neutral;

    private string CapacityLabel(AIModelConfiguration model)
    {
        var context = UsesFallback(model) ? "~" + CompactTokens(ChatContextCapacity.DefaultTokens) : CompactTokens(model.ContextWindow);
        return model.Kind == AIModelKind.Embedding
            ? $"{context} / {L["Router:Dimensions", (object?)model.EmbeddingDimensions ?? "—"]}"
            : $"{context} / {CompactTokens(model.MaxOutputTokens)}";
    }

    private static string CompactTokens(int? count) => WorkspaceModelMetadata.CompactTokens(count);

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        _lifetime.Dispose();
        if (State is not null) await Task.WhenAll(_dialogs.DisposeAsync().AsTask(), State.DisposeAsync().AsTask());
    }

    private sealed record ModelRow(AIProviderSettings Provider, AIModelConfiguration Model);
}
