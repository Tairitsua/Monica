using System.Globalization;
using Microsoft.AspNetCore.Components;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.UI.ObservableInstance.Models;
using Monica.Core.UI.ObservableInstance.Support;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Core.UI.ObservableInstance.Components;

public partial class ObservableRegistry
{
    // Small inventories stay together when grouped. Bound the work for larger deployments.
    private int PageSize => Grouped ? 60 : 15;
    private static readonly string[] FilterKeys = ["health", "group", "type", "evidence", "q", "from", "to"];
    private static readonly string ResetKeys = string.Join(' ', FilterKeys) + " section";
    private static readonly string Preserved = ResetKeys + " sort grouping role focus span";
    private static readonly string[] EvidenceOptions = ["retainedEx", "evictedEx", "full"];
    private static readonly string[] SortOptions = ["attention", "lastRecorded", "retainedEx", "churn", "name"];
    private static readonly (RuntimeResourceHealth State, MoVisualRole Role)[] HealthFacets =
    [
        (RuntimeResourceHealth.Unhealthy, MoVisualRole.Error), (RuntimeResourceHealth.Degraded, MoVisualRole.Warning),
        (RuntimeResourceHealth.Initializing, MoVisualRole.Info), (RuntimeResourceHealth.Healthy, MoVisualRole.Success),
        (RuntimeResourceHealth.Unknown, MoVisualRole.Neutral)
    ];
    private ResourceEvidence[] _matches = [], _healthBase = [];
    private DateTime? _from, _to;
    private int _page;
    private bool? _expanded;
    private string?[] _filterValues = [];

    /// <summary>Gets the shared capture projection.</summary>
    [Parameter, EditorRequired] public ObservableEvidence Evidence { get; set; } = default!;
    /// <summary>Gets the route's current filters and inspector selection.</summary>
    [Parameter, EditorRequired] public ObservableViewQuery Query { get; set; } = default!;
    /// <summary>Publishes parsed registration time bounds to the workspace URL owner.</summary>
    [Parameter] public EventCallback<IReadOnlyDictionary<string, string?>> ChangeFilters { get; set; }
    private bool HasFilters => FilterKeys.Any(key => Query[key] is not null);
    private bool Grouped => Query["grouping"] == "group";
    private bool InvalidInterval => _from > _to || Query["from"] is not null && _from is null || Query["to"] is not null && _to is null;
    private bool Advanced => _expanded ?? (Query["group"] is not null || Query["type"] is not null
        || Query["evidence"] is not null || _from is not null || _to is not null);
    private int Page => Math.Min(_page, Math.Max(0, (_matches.Length - 1) / PageSize));

    protected override void OnParametersSet()
    {
        var filterValues = FilterKeys.Append("role").Append("sort").Append("grouping").Select(key => Query[key]).ToArray();
        if (!_filterValues.SequenceEqual(filterValues)) _page = 0;
        _filterValues = filterValues;
        _from = ReadWallTime("from");
        _to = ReadWallTime("to");
        _healthBase = InvalidInterval ? [] : Evidence.Resources.Where(MatchesOtherFacets).ToArray();
        var filtered = _healthBase.Where(item => Query["health"] is not { } health || item.Health.ToString() == health);
        _matches = (Query["sort"] switch
        {
            "lastRecorded" => filtered.OrderByDescending(item => item.Snapshot.Window?.LastAt)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
            "retainedEx" => filtered.OrderByDescending(item => item.Retained).ThenByDescending(item => item.Snapshot.Window?.Total)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
            "churn" => filtered.OrderByDescending(item => item.EvictedExceptions).ThenByDescending(item => item.Retained)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
            "name" => filtered.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
            _ => filtered
        }).ToArray();
    }

    private bool MatchesOtherFacets(ResourceEvidence item)
    {
        if (Query["group"] is { } group && group != item.GroupKey ||
            Query["type"] is { } type && type != item.TypeKey) return false;

        var evidence = Query["evidence"] switch
        {
            "retainedEx" => item.Retained > 0,
            "evictedEx" => item.EvictedExceptions > 0,
            "full" => item.AtCapacity,
            _ => true
        };
        if (!evidence) return false;

        var registered = Time.ToDisplayTime(item.Snapshot.Resource.RegisteredAt);
        return (_from is null || registered >= _from) && (_to is null || registered <= _to)
            && (Query.Search.Length == 0 || item.MatchesText(Query.Search));
    }

    private DateTime? ReadWallTime(string key) => DateTime.TryParseExact(Query[key], ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"],
        CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : null;

    private Task ChangeDate(string key, DateTime? value) => ChangeFilters.InvokeAsync(new Dictionary<string, string?>
    {
        [key] = value?.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
    });

    private string GroupLabel(ResourceEvidence item) => item.Group ?? L["Design:Ungrouped"].Value;
    private static string Pressed(bool value) => value ? "true" : "false";
    private static string Capitalize(string key) => char.ToUpperInvariant(key[0]) + key[1..];

    private IEnumerable<ResourceEvidence[]> Batches()
    {
        if (!Grouped)
        {
            yield return _matches.Skip(Page * PageSize).Take(PageSize).ToArray();
            yield break;
        }

        var visible = _matches.GroupBy(item => item.GroupKey).SelectMany(group => group)
            .Skip(Page * PageSize).Take(PageSize);
        foreach (var batch in visible.GroupBy(item => item.GroupKey))
            yield return batch.ToArray();
    }
}
