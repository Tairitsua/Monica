using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Facades;
using Monica.AI.Mcp.Facades;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.AgentCapabilities.State;
using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Pages;

/// <summary>Owns the query, snapshot and pending commands for one visit to a capability catalog.</summary>
public abstract class CapabilityCatalogPage : ComponentBase, IAsyncDisposable
{
    private protected abstract AgentCapabilityKind Kind { get; }

    [Inject] private AgentCapabilityFacade CapabilityFacade { get; set; } = null!;
    [Inject] private McpFacade McpFacade { get; set; } = null!;
    [Inject] private protected MoNotifications Notices { get; set; } = null!;
    [Inject] private protected IStringLocalizer<AIResource> L { get; set; } = null!;
    [Inject] private protected NavigationManager NavigationManager { get; set; } = null!;
    [Inject] private AIWorkspaceProbeJournal Observations { get; set; } = null!;

    [SupplyParameterFromQuery(Name = "pick")] private protected string? Pick { get; set; }
    [SupplyParameterFromQuery(Name = "q")] private protected string? Query { get; set; }
    [SupplyParameterFromQuery(Name = "source")] private protected string? Source { get; set; }
    [SupplyParameterFromQuery(Name = "avail")] private protected string? Availability { get; set; }
    [SupplyParameterFromQuery(Name = "inspect")] private protected string? Inspect { get; set; }
    [SupplyParameterFromQuery(Name = "tab")] private protected string? Tab { get; set; }

    private protected readonly OperationLifetime Lifetime = new();
    private protected AgentCapabilityAdministrationState State { get; private set; } = null!;
    private protected bool Busy => State.IsBusy;
    private protected bool HasFilters => !string.IsNullOrWhiteSpace(Query) || Source is not null || Availability is not null;

    /// <inheritdoc />
    protected override Task OnInitializedAsync()
    {
        State = new(CapabilityFacade, McpFacade, L, Observations, Kind);
        return LoadCatalogAsync(false);
    }

    private protected Task ReloadAsync() => LoadCatalogAsync(true);
    private protected virtual Task LoadCatalogAsync(bool reload) => reload ? State.ReloadAsync() : State.LoadAsync();

    private protected bool MatchesQuery(AgentCapabilityEntryInfo entry) =>
        string.IsNullOrWhiteSpace(Query) || Matches(entry.Name) || Matches(entry.Title) || Matches(entry.Description)
        || entry.RequiredModules.Any(Matches) || Matches(entry.SourcePath) || entry.Tools.Any(tool => Matches(tool.Name));

    private protected bool Matches(string? value) => value?.Contains(Query!, StringComparison.OrdinalIgnoreCase) == true;
    private protected static string? Normalize(object? value) => string.IsNullOrWhiteSpace(value?.ToString()) ? null : value.ToString()!.Trim();
    private protected static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private protected void Select(AgentCapabilityEntryInfo entry) => NavigationManager.NavigateTo(Route(("pick", entry.Name)), replace: true);
    private protected void OnSearch(ChangeEventArgs args) => NavigationManager.NavigateTo(Route(("q", Normalize(args.Value))), replace: true);
    private protected void DismissInspection() => NavigationManager.NavigateTo(Route(("inspect", null), ("tab", null)), replace: true);
    private protected void SetInspectorTab(int tab) => NavigationManager.NavigateTo(Route(("tab", tab switch
    {
        1 => "tools",
        2 => Kind == AgentCapabilityKind.Skill ? "resources" : "connection",
        _ => null
    })), replace: true);
    private protected string InspectHref(AgentCapabilityEntryInfo entry, string? tab = null) => Route(("inspect", entry.Key), ("tab", tab));
    private protected string Route(params (string Key, object? Value)[] values) => NavigationManager.GetUriWithQueryParameters(values.ToDictionary(item => item.Key, item => item.Value));

    private protected Task SetCatalogEnabledAsync(bool enabled) => RunMutationAsync(() => State.SetCatalogEnabledAsync(enabled));
    private protected Task SetEntryEnabledAsync(AgentCapabilityEntryInfo entry, bool enabled) => RunMutationAsync(() => State.SetEntryEnabledAsync(entry, enabled));

    private protected async Task RunMutationAsync(Func<Task<CapabilityMutationOutcome>> mutate)
    {
        if (Busy || Lifetime.IsRetired) return;
        ShowMutationOutcome(await mutate());
    }

    private protected void ShowMutationOutcome(CapabilityMutationOutcome outcome)
    {
        if (Lifetime.IsRetired || !outcome.Persisted) return;
        Notices.Publish(outcome.Warning ?? L["Common:Success"].Value,
            outcome.Warning is null ? MoNoticeKind.Success : MoNoticeKind.Warning);
    }

    /// <summary>Cancels and drains the operations owned by this visit.</summary>
    public virtual async ValueTask DisposeAsync() =>
        await Task.WhenAll(Lifetime.RetireAsync().AsTask(), State.DisposeAsync().AsTask());
}
