using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.OpenTelemetry.InProcessCollector.Models;
using Monica.OpenTelemetry.UI.UIOpenTelemetry.State;
using Monica.OpenTelemetry.UI.UIOpenTelemetry.Support;

namespace Monica.OpenTelemetry.UI.UIOpenTelemetry.Pages;

/// <summary>Hosts the metrics observatory and series workbench in one page-owned capture session.</summary>
public partial class UIOpenTelemetryDashboardPage : IAsyncDisposable
{
    /// <summary>The metrics observatory route.</summary>
    public const string PAGE_URL = "/opentelemetry-dashboard";

    /// <summary>The exact-series workbench route.</summary>
    public const string SERIES_URL = "/opentelemetry-dashboard/series";

    [Inject] private IServiceProvider Services { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private ILogger<UIOpenTelemetryDashboardPage> Logger { get; set; } = null!;

    private OpenTelemetryDashboardPageState? _state;
    private Dictionary<string, string?> Query { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    private bool _seriesPage;
    private bool _routing;
    private bool _disposed;
    private int _revisions;
    private string? _instrumentId;
    private string? _encodedSeries;
    private string _overviewUrl = TelemetryRoute.OVERVIEW;
    private string _seriesUrl = TelemetryRoute.SERIES;
    private (bool SeriesPage, string? Instrument, string? Series)? _routeSelection;
    private (string? Instrument, string? Series)? _appliedSelection;

    private string SeriesHref => _seriesPage ? CurrentUrl :
        TelemetryRoute.Update(Navigation.ToAbsoluteUri(_seriesUrl), ("return", _overviewUrl));
    private string CurrentUrl => new Uri(Navigation.Uri).PathAndQuery;

    protected override async Task OnInitializedAsync()
    {
        Navigation.LocationChanged += LocationChanged;
        _state = Services.GetService<OpenTelemetryDashboardPageStateFactory>()?.Create();
        if (_state is not null)
        {
            _state.StateChanged += OnReadChanged;
            // Match the manual-read default of this workbench. Collection cadence is independent.
            await _state.SetAutoRefreshIntervalAsync(null);
        }
        await ReadLocationAsync(Navigation.Uri);
    }

    private void LocationChanged(object? sender, LocationChangedEventArgs args) =>
        Observe(InvokeAsync(() => ReadLocationAsync(args.Location)));

    private void OnReadChanged() => Observe(InvokeAsync(async () =>
    {
        if (_disposed) return;
        StateHasChanged();
        if (!_seriesPage || _routing || _state is null) return;

        var view = _state.ReadView();
        if (view.Snapshot is not { } snapshot || view.Loading || view.Error is not null) return;
        var target = ResolveSeries(snapshot, Query.GetValueOrDefault("instrument") ?? _instrumentId,
            Query.GetValueOrDefault("series") ?? _encodedSeries);
        if (target is null || _appliedSelection == (target.Value.Instrument.InstrumentId, target.Value.Series?.Key)) return;

        _routing = true;
        var revision = _revisions;
        try { await ApplySeriesAsync(target.Value); }
        finally
        {
            if (!_disposed && revision == _revisions)
            {
                _routing = false;
                StateHasChanged();
            }
        }
    }));

    private void Observe(Task task)
    {
        if (!task.IsCompletedSuccessfully) _ = ObserveAsync(task);
    }

    private async Task ObserveAsync(Task task)
    {
        try { await task; }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception exception) { Logger.LogError(exception, "Rendering the OpenTelemetry workbench failed."); }
    }

    private async Task ReadLocationAsync(string location)
    {
        if (_disposed) return;
        var uri = new Uri(location);
        var path = Navigation.ToBaseRelativePath(location).Split('?', '#')[0].TrimEnd('/');
        if (!path.Equals(TelemetryRoute.OVERVIEW, StringComparison.OrdinalIgnoreCase) &&
            !path.Equals(TelemetryRoute.SERIES, StringComparison.OrdinalIgnoreCase)) return;

        _seriesPage = path.Equals(TelemetryRoute.SERIES, StringComparison.OrdinalIgnoreCase);
        Query = TelemetryRoute.Read(uri);
        if (!_seriesPage) _overviewUrl = TelemetryRoute.Update(uri, ("export", null));
        else
            _overviewUrl = TelemetryRoute.OverviewReturn(Query.GetValueOrDefault("return"),
                Navigation.ToAbsoluteUri(TelemetryRoute.OVERVIEW).AbsolutePath);

        var selection = (_seriesPage, Query.GetValueOrDefault("instrument"), Query.GetValueOrDefault("series"));
        if (_state is null || _routeSelection == selection)
        {
            StateHasChanged();
            return;
        }

        _routeSelection = selection;
        var revision = ++_revisions;
        _routing = true;
        _instrumentId = selection.Item2;
        _encodedSeries = selection.Item3;
        StateHasChanged();
        try
        {
            if (!_seriesPage)
            {
                _appliedSelection = null;
                await _state.ReadSelectionAsync(null, null);
                return;
            }
            await ReadSeriesAsync(revision, selection.Item2, selection.Item3);
        }
        finally
        {
            if (!_disposed && revision == _revisions)
            {
                _routing = false;
                StateHasChanged();
            }
        }
    }

    private async Task ReadSeriesAsync(int revision, string? requestedInstrument, string? requestedSeries)
    {
        var state = _state!;
        var snapshot = state.ReadView().Snapshot;
        if (snapshot is null || requestedInstrument is not null &&
            snapshot.Instruments.All(instrument => instrument.InstrumentId != requestedInstrument))
        {
            await state.ReadSelectionAsync(null, null);
            if (_disposed || revision != _revisions) return;
            snapshot = state.ReadView().Snapshot;
        }
        if (snapshot is null) return;
        if (ResolveSeries(snapshot, requestedInstrument, requestedSeries) is { } target)
            await ApplySeriesAsync(target);
        else if (_appliedSelection is not null)
        {
            _appliedSelection = null;
            await state.ReadSelectionAsync(null, null);
        }
    }

    private static (InstrumentSnapshot Instrument, TagSetSamples? Series)? ResolveSeries(OpenTelemetrySnapshot snapshot,
        string? requestedInstrument, string? requestedSeries)
    {
        var instrument = requestedInstrument is null ? DefaultInstrument(snapshot) :
            snapshot.Instruments.FirstOrDefault(instrument => instrument.InstrumentId == requestedInstrument);
        if (instrument is null) return null;

        var series = requestedSeries is null ? TelemetryInstrumentSummary.DefaultSeries(instrument) :
            instrument.TagSets.FirstOrDefault(series => OpenTelemetryJsonSummaryExporter.EncodeUtf16(series.Key) == requestedSeries);
        return requestedSeries is not null && series is null ? null : (instrument, series);
    }

    private async Task ApplySeriesAsync((InstrumentSnapshot Instrument, TagSetSamples? Series) target)
    {
        var (instrument, series) = target;
        _instrumentId = instrument.InstrumentId;
        _encodedSeries = series is null ? null : OpenTelemetryJsonSummaryExporter.EncodeUtf16(series.Key);
        _seriesUrl = TelemetryRoute.Inspect(instrument, series, _overviewUrl);
        var read = (instrument.InstrumentId, series?.Key);
        if (_appliedSelection == read) return;
        _appliedSelection = read;
        await _state!.ReadSelectionAsync(read.InstrumentId, read.Item2);
    }

    private static InstrumentSnapshot? DefaultInstrument(OpenTelemetrySnapshot snapshot) =>
        snapshot.Instruments.OrderBy(instrument =>
            instrument.Overflow ? 0 : instrument.TagSets.Any(series => !double.IsFinite(series.CurrentValue) ||
                !double.IsFinite(series.Delta)) ? 1 : instrument.TagSets.Count > 0 ? 2 : 3)
            .ThenByDescending(instrument => instrument.DroppedSamples).FirstOrDefault();

    private async Task RefreshAsync()
    {
        if (_state is null) return;
        await _state.RefreshAsync();
    }

    private Task SetIntervalAsync(string value) => _state?.SetAutoRefreshIntervalAsync(value switch
    {
        "1s" => TimeSpan.FromSeconds(1),
        "5s" => TimeSpan.FromSeconds(5),
        _ => null
    }) ?? Task.CompletedTask;

    private void SetExportTab(string? value) => ChangeQuery(("export", value));

    private void ApplyQueryChanges((string Key, string? Value)[] changes) => ChangeQuery(changes);

    private void ChangeQuery(params (string Key, string? Value)[] changes)
    {
        var uri = new Uri(Navigation.Uri);
        var next = TelemetryRoute.Update(uri, changes);
        if (next != uri.PathAndQuery + uri.Fragment)
            Navigation.NavigateTo(next, replace: true);
    }

    /// <summary>Releases the route subscription and drains any admitted collector read.</summary>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        Navigation.LocationChanged -= LocationChanged;
        if (_state is not null)
        {
            _state.StateChanged -= OnReadChanged;
            await _state.DisposeAsync();
        }
    }
}
