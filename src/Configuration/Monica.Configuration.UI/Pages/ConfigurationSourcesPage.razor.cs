using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;
using Monica.Configuration.UI.Support;
using Monica.UI.Hosting;
using static Monica.Configuration.UI.Support.ConfigurationSourceEvidence;

namespace Monica.Configuration.UI.Pages;

/// <summary>Reviews runtime provider contributions, contested keys and their complete precedence traces.</summary>
/// <remarks>The page borrows the facades and drains its inventory and definition reads on disposal.</remarks>
public partial class ConfigurationSourcesPage
{
    private static readonly (string Id, string Label)[] SourceFilters =
    [
        ("all", "SourcesDesign:Filter:All"), ("overrides", "SourcesDesign:Filter:Overrides"),
        ("shadowed", "SourcesDesign:Filter:Shadowed"), ("managedKeys", "SourcesDesign:Filter:Managed")
    ];

    [SupplyParameterFromQuery(Name = "file")] private string? FileKey { get; set; }
    [SupplyParameterFromQuery(Name = "q")] private string? Search { get; set; }
    [SupplyParameterFromQuery(Name = "filter")] private string? Filter { get; set; }
    [SupplyParameterFromQuery(Name = "provider")] private string? ProviderKey { get; set; }
    [SupplyParameterFromQuery(Name = "view")] private string? View { get; set; }
    [SupplyParameterFromQuery(Name = "trace")] private string? TracePath { get; set; }
    [SupplyParameterFromQuery(Name = "shadowed")] private string? Shadowed { get; set; }

    private readonly OperationLifetime _operations = new();
    private readonly Dictionary<string, ElementReference> _ladder = [];
    private readonly Dictionary<string, ElementReference> _traceButtons = new(StringComparer.OrdinalIgnoreCase);
    private ConfigurationSourcesPageState _state = null!;
    private ConfigurationSourceEvidence? _evidence;
    private Provider[] _providers = [];
    private Provider? _active;
    private KeyEvidence[] _contested = [];
    private IGrouping<string?, ConfigurationSourceInventoryItem>[] _groups = [];
    private int _visibleCount;
    private bool _loading = true;
    private bool _mobileOpen;
    private bool _metadataOpen;
    private long _generation;
    private ElementReference _traceBack;
    private bool _focusTrace;
    private string? _restorePath;

    private bool IsContested => View == "contested";
    private bool StoreOnly => IsContested && Shadowed == "1";
    private KeyEvidence? Trace => IsContested ? null : _evidence?.Find(TracePath);

    protected override Task OnInitializedAsync()
    {
        _state = new(Diagnostics, L["Common:Errors:LoadFailed"], _operations);
        return LoadAsync();
    }

    private async Task LoadAsync()
    {
        var generation = ++_generation;
        _loading = true;
        try
        {
            await _operations.RunAsync(async token =>
            {
                await _state.LoadAsync();
                if (_operations.IsRetired || generation != _generation) return;
                if (_state.SourceInventories.Value is { } inventories)
                {
                    var evidence = await ConfigurationSourceEvidence.CreateAsync(inventories, Facade, token);
                    if (_operations.IsRetired || generation != _generation) return;
                    _evidence = evidence;
                    ApplyFilters();
                }
                _loading = false;
            });
        }
        catch (OperationCanceledException) when (_operations.IsRetired) { }
    }

    /// <summary>Retires the shared lifetime and waits for all admitted reads.</summary>
    public ValueTask DisposeAsync() => _operations.RetireAsync();

    protected override void OnParametersSet() => ApplyFilters();

    private void ApplyFilters()
    {
        if (_evidence is null) return;
        var query = Search?.Trim() ?? "";
        bool Matches(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        bool KeyMatches(ConfigurationSourceInventoryItem item) => Matches(item.ConfigurationPath)
            || Matches(item.DefinitionKey) || Matches(item.DefinitionDisplayName) || Matches(item.NodeLabel);
        bool SourceMatches(ConfigurationSourceDescriptor source) => Matches(source.DisplayName) || Matches(source.SourceKey)
            || Matches(source.PhysicalPath) || Matches(source.SourcePath) || Matches(source.ProviderType) || Matches(source.Kind.ToString());
        bool Include(ConfigurationSourceInventoryItem item) => Filter switch
        {
            "managedKeys" => item.IsManagedByMonica,
            "shadowed" => !item.IsEffective,
            _ => true
        };

        _contested = _evidence.Contested.Where(key => (!StoreOnly || key.Outcome == Effect.StoreShadowed) && KeyMatches(key.Item)).ToArray();
        _providers = _evidence.Providers.Where(provider => Filter switch
            {
                "managedKeys" => provider.Inventory.ManagedValueCount > 0,
                "shadowed" => provider.Shadowed > 0,
                "overrides" => provider.Overrides > 0,
                _ => true
            })
            .Where(provider => SourceMatches(provider.Source) || provider.Inventory.Items.Any(item => Include(item) && KeyMatches(item)))
            .ToArray();

        var selected = _providers.FirstOrDefault(provider => provider.Source.SourceKey == ProviderKey) ?? _providers.FirstOrDefault();
        if (_active?.Source.SourceKey != selected?.Source.SourceKey)
        {
            _metadataOpen = false;
            _traceButtons.Clear();
        }
        _active = selected;
        if (_active is null)
        {
            _groups = [];
            return;
        }

        var matchAll = SourceMatches(_active.Source);
        _groups = _active.Inventory.Items.Where(item => Include(item) && (matchAll || KeyMatches(item)))
            .GroupBy(item => item.DefinitionKey, StringComparer.OrdinalIgnoreCase).ToArray();
        _visibleCount = _groups.Sum(group => group.Count());
    }

    private void ShowFile(string? key) =>
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("file", key), replace: true);

    private void ChooseView(bool contested, bool storeOnly = false)
    {
        _mobileOpen = false;
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["view"] = contested ? "contested" : null,
            ["shadowed"] = storeOnly ? "1" : null
        }), replace: true);
    }

    private void SelectProvider(string key, string? trace = null)
    {
        _mobileOpen = false;
        var changes = new Dictionary<string, object?> { ["provider"] = key, ["view"] = null, ["shadowed"] = null };
        if (trace is not null)
        {
            changes["trace"] = trace;
            _focusTrace = true;
            // A contested winner can belong to a provider with other shadowed rows.
            if (Filter == "shadowed" || !_providers.Any(provider => provider.Source.SourceKey == key))
                changes["filter"] = null;
        }
        else if (!_providers.Any(provider => provider.Source.SourceKey == key))
        {
            changes["filter"] = null;
            changes["q"] = null;
        }
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameters(changes), replace: true);
    }

    private void ToggleTrace(string? path)
    {
        if (string.Equals(TracePath, path, StringComparison.OrdinalIgnoreCase)) path = null;
        _mobileOpen = false;
        _focusTrace = path is not null;
        _restorePath = path is null ? TracePath : null;
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("trace", path), replace: true);
    }

    private void OnWorkspaceKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Escape" && Trace is not null) ToggleTrace(null);
    }

    private async Task MoveProviderAsync(KeyboardEventArgs args, string key)
    {
        var index = Array.FindIndex(_providers, provider => provider.Source.SourceKey == key);
        if (index < 0) return;
        var target = args.Key switch
        {
            "ArrowDown" => Math.Min(_providers.Length - 1, index + 1),
            "ArrowUp" => Math.Max(0, index - 1),
            "Home" => 0,
            "End" => _providers.Length - 1,
            _ => -1
        };
        if (target < 0 || index == target) return;
        var next = _providers[target].Source.SourceKey;
        if (_ladder.TryGetValue(next, out var element)) await element.FocusAsync();
        SelectProvider(next);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusTrace && Trace is not null && _active is not null)
        {
            _focusTrace = false;
            await _traceBack.FocusAsync(preventScroll: true);
        }
        else if (_restorePath is { } path && Trace is null)
        {
            _restorePath = null;
            if (_traceButtons.TryGetValue(path, out var origin)
                && _groups.Any(group => group.Any(row => string.Equals(row.ConfigurationPath, path, StringComparison.OrdinalIgnoreCase))))
                await origin.FocusAsync(preventScroll: true);
            else if (_active is { } active && _ladder.TryGetValue(active.Source.SourceKey, out var element))
                await element.FocusAsync(preventScroll: true);
        }
    }

    private string BarWidth(int count) =>
        FormattableString.Invariant($"width:{100d * count / _evidence!.MaxSupplied:0.###}%");

    private string ReloadText(ConfigurationSourceDescriptor source) => L[source.ReloadOnChange switch
    {
        null => "Sources:Reload:Unknown", true => "Sources:Reload:Enabled", false => "Sources:Reload:Disabled"
    }];

    private string EvidenceText(ConfigurationSourceInventoryItem item) => item.IsSensitive
        ? ConfigurationDisplayValue.Mask
        : string.IsNullOrEmpty(item.DisplayValue) ? L["SourcesDesign:EmptyValue"].Value : item.DisplayValue;

    private string Resolution(ConfigurationSourceInventoryItem item)
    {
        if (item.IsEffective) return L["Sources:Effective"];
        if (item.BarrierPath is { } barrier) return L["SourcesDesign:Trace:Blocked", BarrierLabel(barrier)];
        return item.OverridingSource is { } higher
            ? L["SourcesDesign:Trace:Shadowed", higher.PriorityIndex]
            : L["Sources:Inventory:Overridden"];
    }

    private string BarrierLabel(string path) => path.Length == 0 ? L["SourcesDesign:Trace:Root"].Value : path;
}
