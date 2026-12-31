using Microsoft.AspNetCore.Components;
using Monica.Core.Results;
using Monica.Core.ApplicationRoles;
using Monica.Core.ObservableInstance.Models;
using Monica.ServiceDiscovery.Models;
using Monica.ServiceDiscovery.UI.State;

namespace Monica.ServiceDiscovery.UI.Workbench;

public partial class ReplicaWorkbench : IDisposable
{
    private CancellationTokenSource? _read;
    private DiscoveryEvidence? _directory;
    private string? _app;
    private Guid? _requested;
    private bool _historyLoaded;
    private bool _historyFailed;
    private bool _limited;
    private bool _failed;
    private bool _loading;
    private DateTime _historyAt;
    private ReplicaEvidence? _board;
    private ReplicaRow? _frozen;
    private IReadOnlyList<ReplicaSummary> _retained = [];

    private DiscoveryEvidence Directory => Workbench.Evidence!;
    private string Lens => Workbench.Param("lens") switch
    {
        "history" => "history", "resource" => "resource", "role" => "role", _ => "replicas"
    };
    private bool Overlay => Lens == "resource" && Workbench.Param("overlay") == "1";
    private bool WantsHistory => Lens == "history" || Overlay || Workbench.Param("history") == "1";
    private int Span => Workbench.Param("span") == "60" ? 60 : 15;
    private ServiceRow? Service => Directory.ServiceById.GetValueOrDefault(_app ?? "");
    private string? Run => Workbench.Param("inspect") is null ? Workbench.Param("run") : null;
    private string? Find => Workbench.Param("find");
    private string? Filter => Workbench.Param("state");
    private string R(string key, params object[] values) => T("replica:" + key, values);
    private static string Short(Guid id) => id.ToString("N")[^4..];
    private string Elapsed(DateTime? time) => ReplicaAge(time, Directory.At);

    private string Age(DateTimeOffset at)
    {
        var seconds = Math.Max(0, (Directory.At - at.UtcDateTime).TotalSeconds);
        return seconds < 60 ? R("Ago", Num(Math.Floor(seconds))) :
            seconds < 3600 ? R("MinutesAgo", Num(Math.Floor(seconds / 60))) : UiTime.Format(at);
    }
    internal static string ResourceLabel(string key) => ShortName(key[(key.IndexOf(':') + 1)..]);
    private static bool NeedsReview(RegisteredRoleHealth? report) =>
        report?.Status is RoleHealthStatus.Degraded or RoleHealthStatus.Unhealthy;
    internal static string Tone(RuntimeResourceHealth health) => health switch
    {
        RuntimeResourceHealth.Healthy => "success", RuntimeResourceHealth.Degraded => "warning",
        RuntimeResourceHealth.Unhealthy => "error", RuntimeResourceHealth.Initializing => "info", _ => "neutral"
    };

    protected override Task OnParametersSetAsync() => LoadAsync(false);

    private async Task LoadAsync(bool force)
    {
        var app = Workbench.SelectedApp;
        var requested = Guid.TryParse(Run, out var id) ? id : (Guid?)null;
        if (_app != app)
        {
            _app = app;
            _directory = null;
            _board = null;
            _loading = false;
            _retained = [];
            _historyLoaded = _limited = false;
            _frozen = null;
        }
        if (_requested != requested) _frozen = null;
        var scan = WantsHistory && (force || !_historyLoaded && !_loading);
        if (!WantsHistory) _historyLoaded = _historyFailed = false;
        if (!force && _directory == Directory && !scan && _requested == requested) return;
        _directory = Directory;
        _requested = requested;
        _read?.Cancel();
        _read = null;
        _loading = false;
        if (string.IsNullOrWhiteSpace(app)) return;

        var publications = Service?.Instances.Select(row => row.State.Diagnostics?.Publication)
            .OfType<ReplicaPublication>().Where(item => item.Enabled).Select(item => item.RunId).ToHashSet() ?? [];
        if (requested.HasValue && _frozen is null) publications.Add(requested.Value);
        using var read = _read = new CancellationTokenSource();
        _loading = true;
        try
        {
            var result = await Workbench.Replicas!.ReadAsync(app, publications, scan, read.Token);
            if (read.IsCancellationRequested) return;
            _failed = result.IsFailure();
            var summaries = result.Data?.Runs ?? [];
            if (scan)
            {
                _historyAt = Directory.At;
                _limited = result.Data?.Truncated == true;
                _historyFailed = _failed;
                _historyLoaded = true;
                _retained = summaries.Where(run => !publications.Contains(run.RunId) || run.RunId == requested).ToArray();
            }
            if (_failed) { _retained = []; _historyFailed = WantsHistory; }
            var visible = _failed ? [] : summaries.Concat(_retained.Where(item =>
                item.CapturedAt.UtcDateTime > Directory.At.AddMinutes(-30))).DistinctBy(run => run.RunId).ToArray();
            _board = new ReplicaEvidence(Directory, app, visible, _failed, Workbench.CanViewHealth);
            if (requested.HasValue && _frozen is null && !_failed)
                _frozen = _board.Current.Concat(_board.History).FirstOrDefault(row => row.RunId == requested);
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        finally
        {
            if (_read == read) { _read = null; _loading = false; }
        }
    }

    private int ActiveTab => _frozen?.Summary is null ? 0 : Workbench.Param("tab") switch { "resources" => 1, "evidence" => 2, _ => 0 };
    private void SelectTab(int index)
    {
        if (index != ActiveTab && _frozen?.Summary is not null && index is >= 0 and <= 2)
            Workbench.Pick("tab", index switch { 1 => "resources", 2 => "evidence", _ => null });
    }
    private void CompareFromRun(string key)
    {
        var past = _frozen?.Registration is null;
        Workbench.SetQuery(false, ("lens", "resource"), ("resource", key), ("tab", null), ("run", null),
            ("overlay", past || Overlay ? "1" : null), ("history", null), ("span", past ? "60" : Workbench.Param("span")));
    }
    private void SelectLens(string lens) => Workbench.SetQuery(false, ("lens", lens == "replicas" ? null : lens),
        ("run", null), ("overlay", null), ("history", null));
    private void Compare(string lens, string key) => Workbench.SetQuery(false, ("lens", lens), (lens, key), ("run", null));
    private string Open(Guid run) => Workbench.Here(("run", run.ToString("N")), ("tab", null), ("inspect", null), ("instance", null));
    private string Registration(string instance) => Workbench.Here(("inspect", _app), ("instance", instance), ("run", null), ("tab", null));
    private void Close() => Workbench.SetQuery(false, ("run", null), ("tab", null));
    private void CloseIfNeeded(bool open) { if (!open) Close(); }

    private bool Matches(ReplicaRow row, string? filter) => filter switch
    {
        "attention" => row.Attention, "missing" => row.Summary is null,
        "healthy" => !row.Attention && row.Observed > 0 && row.Lead?.Health == RuntimeResourceHealth.Healthy,
        "skew" => row.VersionSkew,
        _ => true
    };
    private static readonly string[] Lenses = ["replicas", "resource", "role", "history"];
    private static readonly string[] Filters = ["all", "attention", "missing", "healthy", "skew"];

    public void Dispose() => _read?.Cancel();
}
