using System.Globalization;
using Microsoft.AspNetCore.Components;
using Monica.AI.Chat.Models;
using Monica.AI.Configuration.Models;
using Monica.AI.Models;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.UIProvider.Components;
using Monica.AI.UI.UIProvider.State;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Visual;
using MudBlazor;

namespace Monica.AI.UI.Pages;

/// <summary>Host-wide provider and model inventory, configuration, and evidence.</summary>
public partial class ProviderManagePage
{
    /// <summary>The provider administration route.</summary>
    public const string PAGE_URL = "/ai-providers";

    [Inject] private AIWorkspaceProbeJournal Observations { get; set; } = null!;
    [SupplyParameterFromQuery(Name = "provider")] private string? ProviderId { get; set; }
    [SupplyParameterFromQuery(Name = "q")] private string? Query { get; set; }
    [SupplyParameterFromQuery(Name = "kind")] private string? Kind { get; set; }
    [SupplyParameterFromQuery(Name = "inspect")] private string? Inspect { get; set; }
    [SupplyParameterFromQuery(Name = "tab")] private string? Tab { get; set; }

    private ProviderAdministrationState State = null!;
    private AIAdministrationDialogSession _dialogs = null!;
    private IReadOnlyList<AIProviderSettings> Providers => State.Snapshot.Providers;
    private AIProviderSettings? Focused => Providers.FirstOrDefault(item => Same(item.Configuration.ProviderId, ProviderId));
    private AIProviderInfo? DefaultProvider => Chat.GetDefaultProvider();
    private bool IsModelInspection => Inspect?.StartsWith("model:", StringComparison.OrdinalIgnoreCase) == true;
    private AIProviderSettings? InspectedProvider => IsModelInspection
        ? ModelRows.FirstOrDefault(row => Same(Inspect, ModelKey(row.Provider, row.Model)))?.Provider
        : Providers.FirstOrDefault(provider => Same(Inspect, ProviderKey(provider)));
    private AIModelConfiguration? InspectedModel => IsModelInspection
        ? InspectedProvider?.Configuration.Models.FirstOrDefault(model => Same(Inspect, ModelKey(InspectedProvider!, model))) : null;
    private int InspectorTab => Tab switch { "details" => 1, "probe" => 2, _ => 0 };
    private IReadOnlyList<ModelRow> ModelRows => Providers.SelectMany(provider => provider.Configuration.Models.Select(model => new ModelRow(provider, model))).ToArray();
    private IReadOnlyList<ModelRow> VisibleModels => ModelRows.Where(row =>
        (Focused is null || row.Provider == Focused)
        && (!Enum.TryParse<AIModelKind>(Kind, out var kind) || row.Model.Kind == kind)
        && (string.IsNullOrWhiteSpace(Query) || Matches(row.Model.ModelName) || Matches(row.Model.DisplayName)
            || Matches(DisplayName(row.Provider.Configuration)) || Matches(row.Model.Description))).ToArray();

    protected override Task OnInitializedAsync()
    {
        State = new(Configuration, L, Observations);
        _dialogs = new(DialogService, action => InvokeAsync(action));
        return RefreshAsync();
    }

    private Task RefreshAsync() => State.RefreshAsync();
    private void OnSearch(ChangeEventArgs args) => Navigation.NavigateTo(Route(("q", Normalize(args.Value))));
    private void OnKind(ChangeEventArgs args) => Navigation.NavigateTo(Route(("kind", Normalize(args.Value))));
    private void DismissInspection() => Navigation.NavigateTo(Route(("inspect", null), ("tab", null)), replace: true);
    private void SetInspectorTab(int value) => Navigation.NavigateTo(Route(("tab", value switch { 1 => "details", 2 => "probe", _ => null })), replace: true);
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

    private string? _capacityReadout;

    private void ShowCapacity(AIProviderSettings provider, AIModelConfiguration model) =>
        _capacityReadout = L["Workspace:CapacityReadout", DisplayName(provider.Configuration), model.ModelName, CapacityLabel(model)];

    private void ClearCapacity() => _capacityReadout = null;

    private async Task TestAsync(AIProviderSettings provider, AIModelConfiguration? model)
    {
        if (State.IsBusy || State.IsRetired) return;
        var capture = State.Capture(provider);
        if (model is not null && !await _dialogs.ConfirmAsync(L["Workspace:TestUsesTokens"], L["Workspace:InferenceConfirm", model.ModelName], L["Workspace:TestUsesTokens"])) return;
        await State.TestAsync(capture, model);
        if (!State.IsRetired && model is not null)
            Navigation.NavigateTo(Route(("inspect", ModelKey(provider, model)), ("tab", "probe")));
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
    private string KindLabel(AIModelConfiguration model) => L[model.Kind == AIModelKind.Chat ? "Workspace:ChatKind" : "Settings:Embedding"];
    private string ProviderStatus(AIProviderSettings provider) => L[provider.ValidationErrors.Count > 0 ? "Administration:InvalidConfiguration" : IsReady(provider) ? "Workspace:Ready" : "Administration:ConfigOff"];
    private static MoVisualRole Role(AIProviderSettings provider) => provider.ValidationErrors.Count > 0 ? MoVisualRole.Error : IsReady(provider) ? MoVisualRole.Success : MoVisualRole.Neutral;

    private static string CapacityLabel(AIModelConfiguration model)
    {
        var context = UsesFallback(model) ? "~256K" : CompactTokens(model.ContextWindow);
        return model.Kind == AIModelKind.Embedding
            ? $"{context} · {model.EmbeddingDimensions?.ToString() ?? "—"}d"
            : $"{context} / {CompactTokens(model.MaxOutputTokens)}";
    }

    private static string CompactTokens(int? count) => count switch
    {
        null => "—",
        >= 1048576 and var value when value % 1048576 == 0 => $"{value / 1048576}M",
        >= 1024 and var value when value % 1024 == 0 => $"{value / 1024}K",
        _ => count.Value.ToString("N0", CultureInfo.CurrentCulture)
    };

    private static string CapacityStyle(AIModelConfiguration model)
    {
        var tokens = model.ContextWindow ?? (UsesFallback(model) ? ChatContextCapacity.DefaultTokens : 4096);
        var percentage = (Math.Log2(Math.Clamp(tokens, 4096, 1048576)) - 12) / 8 * 100;
        return FormattableString.Invariant($"width:{Math.Max(1, percentage):0.0}%");
    }

    private static string OutputStyle(int output, int context) => FormattableString.Invariant($"width:{100d * output / context:0.0}%");

    public async ValueTask DisposeAsync()
    {
        if (State is not null) await Task.WhenAll(_dialogs.DisposeAsync().AsTask(), State.DisposeAsync().AsTask());
    }

    private sealed record ModelRow(AIProviderSettings Provider, AIModelConfiguration Model);
}
