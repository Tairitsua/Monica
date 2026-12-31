using Monica.AI.Assistant.UI.Conversation;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Chat.Support;

namespace Monica.AI.UI.Chat.Components;

public partial class ChatTrajectory
{
    [Inject] private IStringLocalizer<AIResource> L { get; set; } = null!;
    [Inject] private IJSRuntime JSRuntime { get; set; } = null!;
    /// <summary>The original conversation and execution ledger to inspect.</summary>
    [Parameter, EditorRequired] public required ChatSession Session { get; set; }
    /// <summary>Optional execution step selected from the chat view.</summary>
    [Parameter] public ChatExecutionStep? SelectedStep { get; set; }

    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Parameter] public string? SelectedRecord { get; set; }
    [Parameter] public EventCallback<string?> SelectedRecordChanged { get; set; }
    /// <summary>Selected record tab supplied by the route owner.</summary>
    [Parameter] public string? Tab { get; set; }
    /// <summary>Reports changes to the selected record tab.</summary>
    [Parameter] public EventCallback<string?> TabChanged { get; set; }
    [Parameter] public string? TimelineMode { get; set; }
    [Parameter] public string? TurnMode { get; set; }
    [Parameter] public string? CallMode { get; set; }
    [Parameter] public string? SearchInUrl { get; set; }
    private bool IsDuration => TimelineMode == "duration";
    private bool HideCalls => CallMode == "folded";
    private bool Docked => Layout is { IsObserved: true, MainWidth: >= 740 };
    private bool _priorDuration;
    private string? _previousTurnMode;
    private const int LedgerRowHeight = 31;
    [CascadingParameter] private ChatWorkbenchLayout? Layout { get; set; }
    private string? _restoreFocusId;

    private readonly TrajectoryViewport _viewport = new();
    private readonly HashSet<string> _folded = [];
    private ChatTrajectoryProjection _projection = ChatTrajectoryProjection.Create([], [], null, DateTimeOffset.UtcNow);
    private List<TrajectoryLedgerRow> _rows = [];
    private IReadOnlyList<TrajectoryTimelineMark> _marks = [];
    private string _query = string.Empty;
    private string? _selectedId, _lastSessionId, _lastSelectedId;
    private double? _dragStart;
    private ElementReference _root, _ledgerRoot, _timelineRoot;
    private ChatTrajectoryInteropSession? _interop;
    private bool _disposed, _suppressClick, _defaultDockDismissed;
    private string? _stripReadout;
    private int Failures => _projection.Records.Count(record => record.IsFailure);
    private int? _revealRow;
    private DateTimeOffset _now;
    private TrajectoryRecord? Selected => _selectedId is { } id
        ? _projection.Records.FirstOrDefault(record => record.Id == id)
        : Docked && !_defaultDockDismissed ? _projection.Records.FirstOrDefault() : null;

    protected override void OnParametersSet()
    {
        _now = DateTimeOffset.UtcNow;
        _projection = ChatTrajectoryProjection.Create(Session, _now);
        if (_lastSessionId != Session.SessionId)
        {
            _lastSessionId = Session.SessionId;
            _lastSelectedId = _selectedId = null;
            _defaultDockDismissed = false;
            _stripReadout = null;
            _folded.Clear();
            _viewport.Reset();
            _previousTurnMode = null;
        }
        if (_priorDuration != IsDuration) { _viewport.Reset(); _priorDuration = IsDuration; _stripReadout = null; }
        _viewport.UpdateExtent(IsDuration ? _projection.ExtentSeconds : _projection.Records.Count);
        _query = SearchInUrl ?? "";
        if (_previousTurnMode != TurnMode)
        {
            _previousTurnMode = TurnMode;
            _folded.Clear();
            if (TurnMode == "folded") foreach (var group in _projection.Groups) _folded.Add(group.Id);
        }
        string? revealRequestedId = null;
        var requested = SelectedRecord ?? (SelectedStep is { } step ? $"step:{step.Id}" : null);
        if (SelectedRecordChanged.HasDelegate || requested != _lastSelectedId)
        {
            var changed = requested != _lastSelectedId;
            _lastSelectedId = requested;
            _selectedId = requested;
            if (changed && Selected is { } selected)
            {
                if (selected.GroupId is { } group) _folded.Remove(group);
                FocusRecord(selected);
                revealRequestedId = selected.Id;
            }
        }
        RebuildRows();
        if (revealRequestedId is { } selection)
        {
            var row = _rows.FindIndex(item => item.Record?.Id == selection);
            if (row >= 0) _revealRow = row;
        }
        RebuildTimeline();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed) return;
        if (_interop is null)
        {
            _interop = new ChatTrajectoryInteropSession(JSRuntime);
            await _interop.InitializeAsync(_root, _ledgerRoot, _timelineRoot);
            if (_disposed) return;
        }
        if (_revealRow is { } row)
        {
            _revealRow = null;
            await _interop.RevealAsync(row, _restoreFocusId);
            _restoreFocusId = null;
        }
    }

    private void Search(string value) => SetQuery("trajectoryQ", string.IsNullOrWhiteSpace(value) ? null : value, replace: true);
    private void ChangeMode(bool duration) => SetQuery("timeline", duration ? "duration" : null);
    private void ToggleCalls() => SetQuery("calls", HideCalls ? null : "folded");
    private void SetQuery(string name, string? value, bool replace = false) =>
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter(name, value), replace: replace);
    private string AxisLabel(int index) => $"+{_viewport.Start + _viewport.Width * index / 4:0.0}s";
    private void ReadMark(TrajectoryTimelineMark mark) => _stripReadout = TimelineLabel(mark);
    private void ClearMark() => _stripReadout = null;
    private void ToggleTurn(string id) { if (!_folded.Add(id)) _folded.Remove(id); RebuildRows(); }
    private void ToggleAll() => SetQuery("turns", TurnMode == "folded" ? null : "folded");
    private void RebuildRows()
    {
        var rows = _projection.Rows(_query, _folded, HideCalls);
        _rows = new(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            // Fit the turn control beside its first visible record while keeping fixed virtual row heights.
            if (row.Group is { } group && index + 1 < rows.Count && rows[index + 1].Record?.GroupId == group.Id)
            {
                row = row with { Record = rows[++index].Record };
            }
            _rows.Add(row);
        }
    }
    private void RebuildTimeline() => _marks = TrajectoryTimelineProjection.Create(_projection, _viewport, _now, !IsDuration);
    private void ChangeViewport(Action change) { change(); RebuildTimeline(); }
    private Task ClearSelectionAsync()
    {
        _restoreFocusId = Selected?.Id;
        _defaultDockDismissed = true;
        _selectedId = null;
        RebuildTimeline();
        if (_restoreFocusId is { } id)
        {
            var row = _rows.FindIndex(row => row.Record?.Id == id);
            if (row >= 0) _revealRow = row;
            else _restoreFocusId = null;
        }
        return SelectedRecordChanged.InvokeAsync(null);
    }

    private Task SelectRecordAsync(string id)
    {
        var record = _projection.Records.FirstOrDefault(record => record.Id == id);
        return record is null ? Task.CompletedTask : SelectRecordAsync(record);
    }

    private Task SelectRecordAsync(TrajectoryRecord record)
    {
        _selectedId = record.Id;
        FocusRecord(record);
        RebuildTimeline();
        return SelectedRecordChanged.InvokeAsync(record.Id);
    }

    private async Task SelectMarkAsync(TrajectoryTimelineMark mark)
    {
        if (_suppressClick) { _suppressClick = false; return; }
        if (mark.Records.Count > 1)
            ChangeViewport(() => _viewport.Focus(Math.Max(0, mark.Start - .05), Math.Max(mark.Start + .1, mark.End + .05)));
        var record = mark.First;
        if (record.GroupId is { } group) _folded.Remove(group);
        _query = string.Empty;
        RebuildRows();
        await SelectRecordAsync(record);
        _revealRow = _rows.FindIndex(row => row.Record?.Id == record.Id);
    }

    private Task SelectMarkWithKeyboardAsync(KeyboardEventArgs args, TrajectoryTimelineMark mark)
        => args.Key is "Enter" or " " ? SelectMarkAsync(mark) : Task.CompletedTask;

    private void FocusRecord(TrajectoryRecord record)
    {
        if (!IsDuration)
        {
            var index = _projection.Records.ToList().FindIndex(item => item.Id == record.Id);
            if (index >= 0 && (index < _viewport.Start || index + 1 > _viewport.End))
                _viewport.Focus(Math.Max(0, index - 1), index + 2);
            return;
        }
        if (_projection.Origin is not { } origin || record.StartedAt is not { } time) return;
        var start = (time - origin).TotalSeconds;
        var end = ((ChatTrajectoryProjection.End(record, _now) ?? time) - origin).TotalSeconds;
        if (start < _viewport.Start || end > _viewport.End) _viewport.Focus(Math.Max(0, start - .5), end + .5);
    }

    private async Task FollowTailAsync()
    {
        _folded.Clear(); _query = string.Empty; RebuildRows();
        ChangeViewport(_viewport.Reset);
        if (_interop is not null) await _interop.FollowAsync();
    }

    private string TimelineLabel(TrajectoryTimelineMark mark) => mark.Records.Count > 1
        ? L["Workbench:TimelineCluster", mark.Records.Count].Value
        : $"{L[mark.First.RoleKey]} · {mark.First.Preview} · {ChatExecutionPresentation.Duration(mark.First.Step?.Duration)}";
    private double X(double seconds) => Math.Clamp((seconds - _viewport.Start) / _viewport.Width, 0, 1) * 1000;
    private double SpanWidth(double start, double end) => Math.Max(2, X(end) - X(start));
    private void BeginInterval(PointerEventArgs args) { _dragStart = args.ClientX; _suppressClick = false; }
    private async Task EndIntervalAsync(PointerEventArgs args)
    {
        var from = _dragStart;
        _dragStart = null;
        if (from is not { } start || Math.Abs(args.ClientX - start) < 12 || _interop is null) return;
        _suppressClick = true;
        var interval = await _interop.IntervalAsync(start, args.ClientX);
        if (_disposed || interval is not { Length: 2 }) return;
        var offset = _viewport.Start;
        var width = _viewport.Width;
        ChangeViewport(() => _viewport.Focus(offset + interval[0] * width, offset + interval[1] * width));
    }
    private void ZoomWheel(WheelEventArgs args) => ChangeViewport(() => _viewport.Zoom(args.DeltaY > 0 ? 1.2 : .8));

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        if (_interop is { } interop) { _interop = null; await interop.DisposeAsync(); }
    }
}
