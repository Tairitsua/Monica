using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Localization;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.UI.ObservableInstance.Models;
using Monica.Core.UI.ObservableInstance.Support;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Core.UI.ObservableInstance.Components;

public partial class ObservableRegistry
{
    private const int PageSize = 15;
    private static readonly string[] FilterKeys = ["health", "group", "type", "evidence", "q", "from", "to"];
    private static readonly string ResetKeys = string.Join(' ', FilterKeys) + " section";
    private static readonly string[] EvidenceOptions = ["retainedEx", "evictedEx", "full"];
    private static readonly string[] SortOptions = ["attention", "lastRecorded", "retainedEx", "churn", "name"];
    private static readonly (string Name, MoVisualRole Role)[] HealthFacets =
        [("Unhealthy", MoVisualRole.Error), ("Degraded", MoVisualRole.Warning), ("Healthy", MoVisualRole.Success),
         ("Initializing", MoVisualRole.Info), ("Unknown", MoVisualRole.Neutral)];
    private ResourceEvidence[] _matches = [], _healthBase = [];
    private DateTime? _from, _to;
    private int _page;
    private bool _matrix;
    private string?[] _filterValues = [];

    /// <summary>Gets the shared capture projection.</summary>
    [Parameter, EditorRequired] public ObservableEvidence Evidence { get; set; } = default!;
    /// <summary>Gets the route's current filters and inspector selection.</summary>
    [Parameter, EditorRequired] public ObservableViewQuery Query { get; set; } = default!;
    /// <summary>Publishes parsed registration time bounds to the workspace URL owner.</summary>
    [Parameter] public EventCallback<IReadOnlyDictionary<string, string?>> ChangeFilters { get; set; }
    /// <summary>Opens the requested frozen resource evidence.</summary>
    [Parameter] public EventCallback<ObservableInspection> Inspect { get; set; }
    /// <summary>Requests source-qualified history clearing after confirmation.</summary>
    [Parameter] public EventCallback<ObservableInstanceSnapshot> Clear { get; set; }
    /// <summary>Disables maintenance while a command is in progress.</summary>
    [Parameter] public bool Busy { get; set; }

    /// <summary>Gets the scope note that follows the registration inventory.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    private bool HasFilters => FilterKeys.Any(key => Query[key] is not null);
    private bool Grouped => Query["grouping"] == "group";
    private int Page => Math.Min(_page, Math.Max(0, (_matches.Length - 1) / PageSize));

    protected override void OnParametersSet()
    {
        var filterValues = FilterKeys.Append("sort").Append("grouping").Select(key => Query[key]).ToArray();
        if (!_filterValues.SequenceEqual(filterValues)) _page = 0;
        _filterValues = filterValues;
        _from = ReadWallTime("from");
        _to = ReadWallTime("to");
        _healthBase = Evidence.Resources.Where(MatchesOtherFacets).ToArray();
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

    private Task Open(ResourceEvidence item, string? tab = null, long? seq = null) => Inspect.InvokeAsync(new ObservableInspection(item.Id, tab, seq));
    private string GroupLabel(ResourceEvidence item) => item.Group ?? L["Design:Ungrouped"].Value;
    private string MatrixLabel(ResourceEvidence item) => $"{item.Name} · {GroupLabel(item)} · {L[$"Design:Standings:{Capitalize(item.Standing)}"]}";
    private static string Pressed(bool value) => value ? "true" : "false";
    private static string Capitalize(string key) => char.ToUpperInvariant(key[0]) + key[1..];

    private IEnumerable<(string Key, int Count, MoVisualRole Role)> Reasons()
    {
        yield return ("Unhealthy", Evidence.Unhealthy.Length, MoVisualRole.Error);
        yield return ("WithEvidence", Evidence.WithEvidence.Length, MoVisualRole.Error);
        yield return ("Evicted", Evidence.Evicted.Length, MoVisualRole.Warning);
        yield return ("Unknown", Evidence.Capture.UnknownCount, MoVisualRole.Neutral);
    }

    private IEnumerable<(string Key, long Count, MoVisualRole Role, string Detail)> Facts()
    {
        var capture = Evidence.Capture;
        yield return ("RetainedRec", Evidence.SourceCount, MoVisualRole.Info, L["Design:SourceSummary"]);
        yield return ("RetainedEx", capture.RetainedExceptions, capture.RetainedExceptions > 0 ? MoVisualRole.Error : MoVisualRole.Neutral,
            capture.RetainedExceptions > 0 ? L["Design:FactRetainedExceptions", Evidence.SourceCount] : L["Design:FactRetainedExceptionsCalm"]);
        yield return ("LifetimeRec", Evidence.Resources.Sum(item => item.Snapshot.Window?.Cleared ?? 0), MoVisualRole.Neutral,
            L["Design:ClearedSummary"]);
        yield return ("LifetimeEx", capture.LifetimeExceptions, Evidence.EvictedExceptions > 0 ? MoVisualRole.Warning :
            capture.LifetimeExceptions > 0 ? MoVisualRole.Error : MoVisualRole.Neutral,
            Evidence.EvictedExceptions > 0 ? L["Design:FactLifetimeExceptions", Evidence.EvictedExceptions] : L["Design:FactLifetimeExceptionsCalm"]);
    }

    private RenderFragment Finding() => builder =>
    {
        void Add(LocalizedString message, params RenderFragment[] values)
        {
            builder.AddContent(0, MoRichFinding.Compose(message.Value, values));
            builder.AddContent(1, " ");
        }
        RenderFragment Link(ResourceEvidence item, MoVisualRole role) => ObservableMarkup.Mark(item.Name, role,
            EventCallback.Factory.Create(this, () => Open(item, item.LatestException is null ? null : "exceptions", item.LatestException)));

        if (Evidence.ReviewCount == 0)
            Add(L["Design:LedeCalm"], ObservableMarkup.Mark(Evidence.Resources.Length, MoVisualRole.Success),
                ObservableMarkup.Mark(Evidence.Capture.RetainedExceptions.ToString("N0"), MoVisualRole.Info));
        if (Evidence.Unhealthy.FirstOrDefault() is { } worst)
            Add(L["Design:LedeUnhealthy"], ObservableMarkup.Mark(Evidence.Unhealthy.Length, worst.StandingRole), Link(worst, worst.StandingRole),
                ObservableMarkup.Mark(worst.Snapshot.Resource.State, worst.StandingRole));
        if (Evidence.Bursts.FirstOrDefault() is { } burst)
            Add(L["Design:LedeBurst"], ObservableMarkup.Mark(Time.FormatTime(burst.Start), MoVisualRole.Error), ObservableMarkup.Mark(burst.Resources.Length, MoVisualRole.Error));
        if (Evidence.WithEvidence.Length > 0)
            Add(L["Design:LedeWithEvidence"], ObservableMarkup.Mark(Evidence.WithEvidence.Length, MoVisualRole.Error),
                ObservableMarkup.Mark(Evidence.WithEvidence.Sum(item => item.Retained), MoVisualRole.Error));
        if (Evidence.Evicted.FirstOrDefault() is { } evicted)
            Add(L["Design:LedeEvicted"], Link(evicted, MoVisualRole.Warning), ObservableMarkup.Mark(evicted.EvictedExceptions, MoVisualRole.Warning));
        if (Evidence.Resources.FirstOrDefault(item => item.Snapshot.Window?.Incomplete == true) is { } failed)
            Add(L["Design:LedeCaptureError"], Link(failed, MoVisualRole.Warning));
    };
}
