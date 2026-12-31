using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Core;
using Monica.Core.Authorization.Models;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Modules;
using Monica.UI.Routing;
using Monica.UI.Shared.Components.Dialogs;
using Monica.UI.Shared.Services;
using static Monica.UI.Authorization.PermissionAtlasModel;

namespace Monica.UI.Authorization;

/// <summary>Read-only service policy snapshot, independent of the current caller's action checks.</summary>
public partial class ServicePermissionCatalog : IDisposable
{
    [CascadingParameter] private Task<AuthenticationState> Authentication { get; set; } = null!;
    [SupplyParameterFromQuery(Name = "q")] private string? Query { get; set; }
    [SupplyParameterFromQuery(Name = "search")] private string? Incoming { get; set; }
    [SupplyParameterFromQuery(Name = "scope")] private string? Scope { get; set; }
    [SupplyParameterFromQuery(Name = "group")] private string? Group { get; set; }
    [SupplyParameterFromQuery(Name = "rule")] private string? Rule { get; set; }
    [SupplyParameterFromQuery(Name = "trait")] private string? Trait { get; set; }
    [SupplyParameterFromQuery(Name = "effect")] private string? Effect { get; set; }
    [SupplyParameterFromQuery(Name = "resource")] private string? Resource { get; set; }
    [SupplyParameterFromQuery(Name = "sort")] private string? Sort { get; set; }
    [SupplyParameterFromQuery(Name = "map")] private string? Map { get; set; }
    [SupplyParameterFromQuery(Name = "inspect")] private string? Inspect { get; set; }

    private MoQueryNavigation _navigation = null!;
    private CancellationTokenSource? _load;
    private Task<AuthenticationState>? _identity;
    private PermissionAtlasModel? _model;
    private PermissionItem[] _filtered = [];
    private Dictionary<PermissionRuleKind, int> _counts = [];
    private int _maxEffect;
    private ElementReference _search;
    private bool _focusLedger;
    private bool _groupSearch;
    private bool _showFilters;
    private bool _busy;
    private bool _failed;
    private string? _accountItem;
    private string? _lastIncoming;
    private string _service = "";
    private string Search => Query ?? Incoming ?? "";
    private int FilterCount => new[] { Scope, Group, Rule, Trait, Effect, Resource }.Count(Active);
    private bool Filtered => FilterCount > 0 || Active(Search);
    private static bool Active(string? value) => !string.IsNullOrWhiteSpace(value);

    protected override void OnInitialized()
    {
        _navigation = new(Navigation);
        _service = Services.GetService<ModuleShellUIOption>()?.GetAppName() ?? Application.ResolveAppName(fallback: nameof(Monica));
    }

    protected override async Task OnParametersSetAsync()
    {
        _navigation.Observe(Navigation.Uri);
        if (Active(Inspect)) _accountItem = null;
        if (Incoming != _lastIncoming)
        {
            _focusLedger = Active(Incoming);
            _lastIncoming = Incoming;
        }
        if (_load is null || _identity != Authentication)
        {
            _identity = Authentication;
            _model = null;
            _accountItem = null;
            await LoadAsync();
        }
        else ApplyFilters();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusLedger && _model?.Items.Length > 0 && !Active(Inspect))
        {
            _focusLedger = false;
            await _search.FocusAsync();
        }
    }

    private async Task LoadAsync()
    {
        _load?.Cancel();
        _load?.Dispose();
        _load = new();
        var token = _load.Token;
        _busy = true;
        _failed = false;
        try
        {
            if (!await PageAccess.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.Permissions, token))
            {
                if (!token.IsCancellationRequested) _model = null;
                return;
            }
            var full = await Diagnostics.GetPermissionsAsync(token);
            var details = full.Data;
            if (token.IsCancellationRequested) return;
            if (details is null && _model is { CanInspect: true }) _model = null;
            var rules = details?.Select(rule => new ModuleCatalogPermission(rule)).ToArray()
                ?? (await Diagnostics.GetCatalogAsync(token)).Data?.Permissions.ToArray();
            if (rules is null)
            {
                if (!token.IsCancellationRequested) _failed = true;
                return;
            }
            var model = await Presentation.ForServiceAsync(rules, details, token);
            if (token.IsCancellationRequested) return;
            if (_model is not null) Notifications.Publish(L["Catalog:RefreshedToast"], MoNoticeKind.Success);
            _model = model;
            _counts = Rules.ToDictionary(rule => rule, rule => model.Items.Count(item => item.Rule!.RuleKind == rule));
            _maxEffect = model.Items.GroupBy(item => item.Effect).Select(group => group.Count()).DefaultIfEmpty(1).Max();
            ApplyFilters();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            _failed = true;
            Logger.LogError(ex, "Failed to load the service permission catalog.");
        }
        finally
        {
            if (!token.IsCancellationRequested) _busy = false;
        }
    }

    private void ApplyFilters()
    {
        if (_model is null) return;
        // The module workbench links to one group. A rule source may mention that
        // group alongside unrelated permissions, so only free-text searches scan sources.
        _groupSearch = Query is null && Active(Incoming) &&
            _model.Groups.Any(group => string.Equals(group.Name, Incoming, StringComparison.OrdinalIgnoreCase));
        var items = _model.Items.Where(Matches);
        var ordered = Sort switch
        {
            "group" => items.OrderBy(item => item.Group),
            "name" => items.OrderBy(item => item.Name),
            _ => items.OrderBy(item => Array.IndexOf(Rules, item.Rule!.RuleKind))
                .ThenByDescending(item => item.HighRisk)
                .ThenByDescending(item => Required(item))
        };
        _filtered = ordered.ThenBy(item => item.Name).ToArray();
    }

    private static bool Required(PermissionItem item) => item.Rule!.EffectiveResourceMode == PermissionResourceMode.Required;
    private static bool Sensitive(PermissionItem item) => item.Rule!.Traits.HasFlag(PermissionTraits.Sensitive);
    private static bool Blocked(PermissionItem item) => item.Rule!.RuleKind is PermissionRuleKind.Deny or PermissionRuleKind.Unconfigured;
    private bool Matches(PermissionItem item) => MatchesExcept(item, null);

    private bool MatchesExcept(PermissionItem item, string? except)
    {
        if (Active(Scope) && Scope != item.Scope.ToString() || Active(Effect) && Effect != item.Effect.ToString() ||
            except != "group" && Active(Group) && Group != item.Group ||
            except != "rule" && Active(Rule) && Rule != item.Rule!.RuleKind.ToString() ||
            except != "resource" && Resource == "Required" && !Required(item) ||
            except != "trait" && (Trait == "high-risk" && !item.HighRisk || Trait == "Sensitive" && !Sensitive(item))) return false;
        if (_groupSearch) return string.Equals(item.Group, Incoming, StringComparison.OrdinalIgnoreCase);
        if (!Active(Search)) return true;
        var query = Search.Trim();
        bool Has(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        return Has(item.Name) || Has(item.Group) || Has(item.GroupLabel) || Has(item.Action) || Has(item.ShortAction)
            || item.Places.Any(place => Has(place.Title)) || Has(item.Rule!.ReasonCode)
            || Has(item.Details?.PolicyName) || Has(item.Details?.Source) || Has(item.Details?.ResourceType?.FullName);
    }

    private int Count(string facet, Func<PermissionItem, bool> include)
        => _model!.Items.Count(item => include(item) && MatchesExcept(item, facet));

    private void Set(string key, string? value, bool replace = false)
        => _navigation.Set(new Dictionary<string, object?> { [key] = Active(value) ? value : null }, replace);

    private void ChangeSearch(string? value) => _navigation.Set(new Dictionary<string, object?>
        { ["q"] = value == "" ? null : value, ["search"] = null }, replace: true);

    private void ShowResults(string? key = null, string? value = null)
    {
        _showFilters = false;
        _focusLedger = true;
        var changes = new Dictionary<string, object?>
        {
            ["q"] = null, ["search"] = null, ["group"] = null, ["rule"] = null, ["scope"] = null,
            ["trait"] = null, ["resource"] = null, ["effect"] = null, ["inspect"] = null
        };
        if (key is not null) changes[key] = value;
        _navigation.Set(changes);
    }

    private void OpenRule(string name) => Set("inspect", name);
    private void ToggleGroup(string name) => Set("group", Group == name ? null : name);
    private void ToggleEffect(string effect) => Set("effect", Effect == effect ? null : effect);
    private void CloseRule() => Set("inspect", null, replace: true);
    private void ShowAccess(string name)
    {
        CloseRule();
        _accountItem = name;
    }

    public void Dispose()
    {
        _load?.Cancel();
        _load?.Dispose();
    }
}
