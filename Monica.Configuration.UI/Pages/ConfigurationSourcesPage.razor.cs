using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;

namespace Monica.Configuration.UI.Pages;

/// <summary>Reviews runtime provider contributions and their effective or overridden values.</summary>
/// <remarks>The page owns inventory reads and file dialogs. Await teardown to drain admitted work; services remain borrowed.</remarks>
public partial class ConfigurationSourcesPage
{
    /// <summary>Gets the runtime configuration sources route.</summary>
    public const string PAGE_URL = ConfigurationUiRoutes.SOURCES_ROUTE;
    private readonly ConfigurationOperationLifetime _operations = new();
    private ConfigurationSourcesPageState? _state;
    [SupplyParameterFromQuery(Name = "file")] private string? FileKey { get; set; }
    private ConfigurationScrollInteropSession? _scroll;
    private int? _scrollToPriority;
    private IReadOnlyList<ConfigurationSourceInventory> _sourceInventories => _state?.SourceInventories.Value ?? _state?.SourceInventories.StaleValue ?? [];
    private bool _loading => _state?.Loading ?? true;
    private bool _hasLoadedSourceInventories => _state?.SourceInventories.HasLoaded == true || _state?.SourceInventories.StaleValue is not null;
    private string? _sourceInventoryLoadError => _state?.SourceInventories.Error;
    private DateTimeOffset? _sourceInventoriesObservedAtUtc => _state?.SourceInventories.ObservedAtUtc ?? _state?.SourceInventories.StaleAt;

    protected override async Task OnInitializedAsync()
    {
        _state = new(Facade, L["Common:Errors:LoadFailed"], _operations, Visibility.ShowSensitiveValues);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_operations.IsRetired || _state is null) return;
        try { await _state.LoadAsync(); }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
    }

    private void ShowFile(string? key) =>
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("file", key), replace: true);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_scrollToPriority is not { } priority || _operations.IsRetired) return;
        _scrollToPriority = null;
        _scroll ??= new(JS);
        await _scroll.ScrollIntoViewAsync($"cfg-source-dossier-{priority}");
    }

    /// <summary>Drains inventory reads and retires the page's scrolling interop module.</summary>
    public async ValueTask DisposeAsync()
    {
        await _operations.RetireAsync();
        if (_scroll is not null) await _scroll.DisposeAsync();
    }

    private string SourcePath(ConfigurationSourceDescriptor source)
    {
        return source.PhysicalPath ?? source.SourcePath ?? source.ProviderType;
    }

    private string ReloadText(ConfigurationSourceDescriptor source)
    {
        return source.ReloadOnChange is null
            ? L["Sources:Reload:Unknown"]
            : source.ReloadOnChange.Value ? L["Sources:Reload:Enabled"] : L["Sources:Reload:Disabled"];
    }

    private IReadOnlyList<SourceInventoryGroup> SourceInventoryGroups(ConfigurationSourceInventory inventory)
    {
        return inventory.Items
            .GroupBy(SourceInventoryGroupKey)
            .Select(group =>
            {
                var items = group
                    .OrderBy(static item => item.RelativeConfigurationPath, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return new SourceInventoryGroup(
                    GroupTitle(items[0]),
                    GroupSubtitle(items[0]),
                    items,
                    items.Count(static item => item.IsEffective),
                    items.Count(static item => !item.IsManagedByMonica));
            })
            .OrderBy(group => group.UnmanagedCount > 0 ? 1 : 0)
            .ThenBy(group => group.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private string SourceInventoryGroupKey(ConfigurationSourceInventoryItem item)
    {
        return item.IsManagedByMonica
            ? item.DefinitionKey ?? item.DefinitionDisplayName ?? item.ConfigurationPath
            : L["Sources:Inventory:UnmanagedDefinition"].Value;
    }

    private string GroupTitle(ConfigurationSourceInventoryItem item)
    {
        return item.IsManagedByMonica
            ? item.DefinitionDisplayName ?? L["Sources:Inventory:UnknownDefinition"]
            : L["Sources:Inventory:UnmanagedDefinition"];
    }

    private string GroupSubtitle(ConfigurationSourceInventoryItem item)
    {
        if (!item.IsManagedByMonica)
        {
            return L["Sources:Inventory:RuntimeKey"];
        }

        return item.DefinitionKey ?? string.Empty;
    }

    private string FieldLabel(ConfigurationSourceInventoryItem item)
    {
        return string.IsNullOrWhiteSpace(item.NodeLabel)
            ? item.RelativeConfigurationPath
            : item.NodeLabel!;
    }

    private string DisplayValue(ConfigurationSourceInventoryItem item)
    {
        return Visibility.ShouldMask(item.IsSensitive) ? L["State:Value:Sensitive"] : item.DisplayValue ?? L["Value:States:Empty"];
    }

    private ConfigurationSourceDescriptor? OverridingSourceFor(
        ConfigurationSourceInventoryItem item,
        ConfigurationSourceDescriptor currentSource)
    {
        if (item.IsEffective)
        {
            return null;
        }

        return item.OverridingSource ?? _sourceInventories
            .OrderByDescending(static inventory => inventory.Source.PriorityIndex)
            .FirstOrDefault(inventory =>
                !string.Equals(inventory.Source.SourceKey, currentSource.SourceKey, StringComparison.Ordinal)
                && inventory.Items.Any(candidate => candidate.IsEffective && HasSameConfigurationPath(candidate, item)))
            ?.Source;
    }

    private string OverriddenTooltip(ConfigurationSourceDescriptor? source)
    {
        return source is null
            ? L["Sources:Inventory:OverriddenUnknownTooltip"]
            : L["Sources:Inventory:OverriddenTooltip", source.DisplayName, source.PriorityIndex, SourcePath(source)];
    }

    private static bool HasSameConfigurationPath(
        ConfigurationSourceInventoryItem left,
        ConfigurationSourceInventoryItem right)
    {
        return string.Equals(left.ConfigurationPath, right.ConfigurationPath, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record SourceInventoryGroup(
        string Title,
        string Subtitle,
        IReadOnlyList<ConfigurationSourceInventoryItem> Items,
        int EffectiveCount,
        int UnmanagedCount);

    [SupplyParameterFromQuery(Name = "q")] private string? Search { get; set; }
    [SupplyParameterFromQuery(Name = "filter")] private string? Filter { get; set; }
    [SupplyParameterFromQuery(Name = "provider")] private string? Provider { get; set; }
    private static readonly (string Id, string Label)[] SourceFilters =
        [("All", "Console:Sources:FilterAll"), ("Writable", "Console:Sources:FilterWritable"),
         ("Overridden", "Console:Sources:FilterOverridden"), ("Managed", "Console:Sources:FilterManaged")];
    private readonly Dictionary<string, ElementReference> _ladder = [];
    private readonly Dictionary<string, bool> _opened = [];
    private string? ActiveKey => Provider ?? _sourceInventories.FirstOrDefault()?.Source.SourceKey;
    private int Effective => _sourceInventories.Sum(i => i.EffectiveValueCount);
    private int ManagedEffective => _sourceInventories.Sum(i => i.Items.Count(v => v.IsManagedByMonica && v.IsEffective));
    private int Shadowed => _sourceInventories.Sum(i => i.SuppliedValueCount - i.EffectiveValueCount);
    private string BarWidth(int count) => FormattableString.Invariant($"width:{100d * count / Math.Max(1, _sourceInventories.Max(i => i.SuppliedValueCount)):0.###}%");

    private bool IsExpanded(string key) => _opened.TryGetValue(key, out var expanded) ? expanded :
        Provider == key || _sourceInventories.Take(3).Any(i => i.Source.SourceKey == key);

    private void SelectProvider(string key)
    {
        _opened[key] = true;
        _scrollToPriority = _sourceInventories.FirstOrDefault(item => item.Source.SourceKey == key)?.Source.PriorityIndex;
        var target = FilteredSourceInventories.Any(item => item.Source.SourceKey == key)
            ? Navigation.GetUriWithQueryParameter("provider", key)
            : Navigation.GetUriWithQueryParameters(new Dictionary<string, object?> { ["provider"] = key, ["q"] = null, ["filter"] = null });
        Navigation.NavigateTo(target, replace: true);
    }

    private async Task MoveProviderAsync(KeyboardEventArgs args, string key)
    {
        var keys = _sourceInventories.Select(i => i.Source.SourceKey).ToArray();
        var index = Array.IndexOf(keys, key);
        if (index < 0) return;
        var target = args.Key switch
        {
            "ArrowDown" => Math.Min(keys.Length - 1, index + 1),
            "ArrowUp" => Math.Max(0, index - 1),
            "Home" => 0,
            "End" => keys.Length - 1,
            _ => -1
        };
        if (target < 0) return;
        var next = keys[target];
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("provider", next), replace: true);
        if (_ladder.TryGetValue(next, out var element)) await element.FocusAsync();
    }

    private void SelectFilter(string filter) => SetQuery(nameof(Filter), filter == "All" ? null : filter);
    private void SetQuery(string name, string? value) => Navigation.NavigateTo(
        Navigation.GetUriWithQueryParameter(name == nameof(Search) ? "q" : "filter", string.IsNullOrWhiteSpace(value) ? null : value), replace: true);

    private IEnumerable<ConfigurationSourceInventory> FilteredSourceInventories => _sourceInventories.Where(inventory =>
        (Filter switch { "Writable" => inventory.Source.IsWritable, "Managed" => inventory.Source.IsManagedByMonica,
            "Overridden" => inventory.SuppliedValueCount > inventory.EffectiveValueCount, _ => true }) && SourceMatches(inventory));

    private bool SourceMatches(ConfigurationSourceInventory inventory)
    {
        if (string.IsNullOrWhiteSpace(Search)) return true;
        bool Matches(string? text) => text?.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase) == true;
        var source = inventory.Source;
        return new[] { source.DisplayName, source.SourceKey, source.PhysicalPath, source.SourcePath, source.ProviderType, source.Kind.ToString() }.Any(Matches)
            || inventory.Items.Any(i => Matches(i.ConfigurationPath) || Matches(i.DefinitionKey) || Matches(i.DefinitionDisplayName) || Matches(i.NodeLabel));
    }
}
