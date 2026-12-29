using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Monica.Core.UI.ObservableInstance.Models;
using Monica.Core.UI.ObservableInstance.Support;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Core.UI.ObservableInstance.Components;

public partial class ObservableExceptions
{
    private const int PageSize = 7;
    private const string ResetKeys = "exType source group level q from to range record section";
    private static readonly string[] FilterKeys = ["exType", "source", "group", "level", "q", "from", "to", "range"];
    private static readonly LogLevel[] MainLevels = [LogLevel.Critical, LogLevel.Error, LogLevel.Warning];
    private ObservableEvidence? _previous;
    private string?[] _filters = [];
    private ExceptionRow[] _levelBase = [], _matches = [];
    private ExceptionRow? _selected;
    private (string Type, int Count, string? Source)? _frequent;
    private Lane[] _lanes = [];
    private int _page;
    private int _columns = 16;
    private int? _selectedColumn;
    private bool _byInstance;
    private bool _custom;
    private bool _invalidWallTime;
    private long _start, _end;
    private DateTime? _from, _to;

    /// <summary>Current authorized capture, scoped before directory filtering.</summary>
    [Parameter, EditorRequired] public ObservableEvidence Evidence { get; set; } = default!;
    /// <summary>URL filters and registration-qualified selection.</summary>
    [Parameter, EditorRequired] public ObservableViewQuery Query { get; set; } = default!;
    /// <summary>Whether the capture includes authorized stack text.</summary>
    [Parameter] public bool CanViewStacks { get; set; }
    /// <summary>Publishes time bounds and selection using the workspace's query owner.</summary>
    [Parameter] public EventCallback<IReadOnlyDictionary<string, string?>> ChangeFilters { get; set; }

    private bool HasFilters => FilterKeys.Any(key => Query[key] is not null);
    private bool CustomBounds => Query["from"] is not null || Query["to"] is not null;
    private bool InvalidInterval => _from >= _to || Query["from"] is not null && _from is null || Query["to"] is not null && _to is null;
    private string? Range => !CustomBounds && Query["range"] is "5" or "15" ? Query["range"] : null;
    private IEnumerable<LogLevel> Levels => MainLevels.Concat(Evidence.Exceptions.Select(item => item.Entry.Level)
        .Where(level => !MainLevels.Contains(level)).Distinct().OrderDescending());

    protected override void OnParametersSet()
    {
        var filters = FilterKeys.Select(key => Query[key]).ToArray();
        var changed = _previous != Evidence || !_filters.SequenceEqual(filters);
        if (changed)
        {
            _previous = Evidence;
            _filters = filters;
            _invalidWallTime = false;
            _from = Query.Bound("from") ?? (Range is { } range ? Evidence.ReadAt.AddMinutes(range == "5" ? -5 : -15) : null);
            _to = Query.Bound("to");
            _levelBase = InvalidInterval ? [] : Evidence.Exceptions.Where(Matches).ToArray();
            _matches = _levelBase.Where(row => Query["level"] is not { } level || row.Level == level).ToArray();
            var frequent = _matches.GroupBy(row => row.Type).MaxBy(group => group.Count());
            _frequent = frequent is null ? null : (frequent.First().ShortType, frequent.Count(),
                frequent.GroupBy(row => row.Source).MaxBy(group => group.Count())?.Key?.Name);
        }

        var byInstance = !Query.Unassigned && Query["lane"] == "instance";
        if (changed || _byInstance != byInstance)
        {
            _byInstance = byInstance;
            Plot();
        }

        var index = Query.Record is { } key ? Array.FindIndex(_matches, row => row.Key == key) : 0;
        _selected = index >= 0 && index < _matches.Length ? _matches[index] : null;
        _page = Math.Max(0, index) / PageSize;
        _selectedColumn = _selected is null ? null : Column(_selected);
    }

    private bool Matches(ExceptionRow item)
    {
        if (Query["exType"] is { } type && item.Type != type ||
            Query["source"] is { } source && item.Source?.Id != source ||
            Query["group"] is { } group && item.Source?.GroupKey != group ||
            item.Entry.Timestamp < _from || item.Entry.Timestamp >= _to)
            return false;

        var entry = item.Entry;
        return Query.Search.Length == 0 || ObservableText.Contains(Query.Search, item.Source?.Id, item.Source?.Name,
            item.Source?.Group, item.Type, entry.Template, entry.Category, entry.TraceId, entry.SpanId,
            entry.OperationId, entry.InvocationId, entry.MessageId, entry.ExecutionId, entry.ComponentType,
            entry.Message, entry.Details, $"#{entry.Sequence}");
    }

    private void Plot()
    {
        _lanes = [];
        if (_matches.Length == 0) return;

        var first = _matches[^1].Entry.Timestamp;
        _start = Epoch(_from ?? first.AddTicks(-(first.Ticks % TimeSpan.TicksPerMinute)));
        _end = _to.HasValue ? Epoch(_to.Value) : Epoch(Evidence.ReadAt) + 1;
        _end = Math.Max(_end, Epoch(_matches[0].Entry.Timestamp) + 1);
        _lanes = _matches.GroupBy(row => _byInstance ? row.Source!.Id : row.Type)
            .Select(group => new Lane(group.Key, _byInstance ? group.First().Source!.Name : group.First().ShortType,
                group.Count(), group.GroupBy(Column).OrderBy(bucket => bucket.Key)
                    .Select(bucket => new Cell(bucket.Key, bucket.ToArray(), bucket.Max(row => row.Entry.Level))).ToArray()))
            .OrderByDescending(lane => lane.Total).ThenBy(lane => lane.Label, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void Resize(ChangeEventArgs args)
    {
        if (!int.TryParse(args.Value?.ToString(), out var count) || count is < 4 or > 42 || _columns == count) return;
        _columns = count;
        Plot();
        _selectedColumn = _selected is null ? null : Column(_selected);
    }

    private static long Epoch(DateTime instant) => new DateTimeOffset(instant).ToUnixTimeMilliseconds();
    private int Column(ExceptionRow row) => (int)((Epoch(row.Entry.Timestamp) - _start) * _columns / (_end - _start));
    private int TickCount => _columns < 11 ? 1 : _columns < 19 ? 2 : 4;
    private string Cursor(int column) => FormattableString.Invariant($"left:{(column + .5) * 100 / _columns:0.####}%");
    private string Label(ExceptionRow row) =>
        $"{Time.FormatTime(row.Entry.Timestamp)}  {row.Source?.Name ?? L["Design:Unassigned"].Value} · {row.ShortType} #{row.Entry.Sequence}";

    private Task ChangePage(int page) => ChangeFilters.InvokeAsync(new Dictionary<string, string?>
    {
        ["record"] = _matches[(page - 1) * PageSize].Key
    });

    private void HideCustom()
    {
        _custom = false;
        _invalidWallTime = false;
    }

    private Task ToggleCustom()
    {
        if (!CustomBounds)
        {
            _custom = !_custom;
            return Task.CompletedTask;
        }
        HideCustom();
        return ChangeFilters.InvokeAsync(new Dictionary<string, string?>
        {
            ["from"] = null, ["to"] = null, ["range"] = null, ["record"] = null
        });
    }

    private string? InputTime(string key) => Query.Bound(key) is { } at
        ? Time.ToDisplayTime(at).ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture) : null;

    private Task ChangeTime(string key, ChangeEventArgs args)
    {
        var text = args.Value?.ToString();
        string? value = null;
        _invalidWallTime = false;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!DateTime.TryParseExact(text, ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFF"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall) || Time.TimeZone.IsInvalidTime(wall))
            {
                _invalidWallTime = true;
                return Task.CompletedTask;
            }
            value = ObservableViewQuery.Epoch(TimeZoneInfo.ConvertTimeToUtc(wall, Time.TimeZone));
        }
        _custom = true;
        return ChangeFilters.InvokeAsync(new Dictionary<string, string?> { [key] = value, ["range"] = null, ["record"] = null });
    }

    internal static string LevelIcon(LogLevel level) => level switch
    {
        LogLevel.Critical => MoIcons.Zap,
        LogLevel.Error => MoIcons.Error,
        LogLevel.Warning => MoIcons.Warning,
        _ => MoIcons.Info
    };

    private static string Pressed(bool active) => active ? "true" : "false";
    private static string Tone(LogLevel level) => ResourceEvidence.LevelRole(level).ToCssClass();
    private sealed record Lane(string Key, string Label, int Total, Cell[] Cells);
    private sealed record Cell(int Index, ExceptionRow[] Items, LogLevel Level);
}
