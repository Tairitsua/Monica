using Monica.AI.Chat.Services;
using System.Text.Json;
using Monica.AI.Chat.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Localization;
using Monica.AI.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.Skills;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.UI.AgentCapabilities.State;
using Monica.AI.UI.Chat.State;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Shared.Support;
using Monica.Core.Results;
using Monica.UI.Authorization;
using Monica.UI.Hosting;
using Monica.UI.Routing;

namespace Monica.AI.UI.Pages;

/// <summary>Compares a permitted assistant catalog with this host’s publication decisions.</summary>
public partial class ToolCatalogPage : IAsyncDisposable
{
    [Inject] private IStringLocalizer<AIResource> L { get; set; } = null!;
    [Inject] private AgentCapabilityFacade Capabilities { get; set; } = null!;
    [Inject] private AIWorkspacePublications Publications { get; set; } = null!;
    [Inject] private IPageAccess PageAccess { get; set; } = null!;
    [Inject] private ChatSessionWorkspace Sessions { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    [SupplyParameterFromQuery(Name = "endpoint")] private string? Endpoint { get; set; }
    [SupplyParameterFromQuery(Name = "source")] private string? Source { get; set; }
    [SupplyParameterFromQuery(Name = "view")] private string? View { get; set; }
    [SupplyParameterFromQuery(Name = "against")] private string? Against { get; set; }
    [SupplyParameterFromQuery(Name = "q")] private string? Query { get; set; }
    [SupplyParameterFromQuery(Name = "origin")] private string? Origin { get; set; }
    [SupplyParameterFromQuery(Name = "state")] private string? State { get; set; }
    [SupplyParameterFromQuery(Name = "tool")] private string? Selected { get; set; }
    [SupplyParameterFromQuery(Name = "tab")] private string? Tab { get; set; }

    private readonly OperationLifetime _lifetime = new();
    private AgentCapabilityManagementInfo? _snapshot;
    private IReadOnlyDictionary<string, ToolManifest> _manifests = new Dictionary<string, ToolManifest>();
    private bool _loading, _chat, _denied;
    private DateTimeOffset? _captured;
    private string? _error;
    private string _endpoint = "";
    private ToolManifest? _manifest, _target;
    private string? _compareTo;
    private DirectoryTool[] _all = [], _visible = [];
    private DirectoryTool? _selected;
    private ElementReference _detail, _list;
    private readonly Dictionary<string, ElementReference> _buttons = [];
    private const int PageSize = 40;
    private int _limit = PageSize;
    private (string Endpoint, string? Source, string? State, string? Origin, string? Query, string? Comparison) _filters;
    private (AgentCapabilityManagementInfo? Snapshot, string? Endpoint, ToolManifest? Target) _catalog;
    private ToolManifest? _lastExport;
    private string? _export;

    protected override Task OnInitializedAsync() => Load();
    protected override void OnParametersSet() => Project();

    private async Task Load()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            await _lifetime.RunAsync(async ct =>
            {
                var data = await Capabilities.GetManagementInfoAsync(ct);
                if (!data.IsSuccess() || data.Data is not { } snapshot)
                {
                    _error = data.Message ?? L["Directory:Unavailable"];
                    _snapshot = null;
                    return;
                }
                _manifests = await Publications.ReadAsync(snapshot, ct);
                _chat = await PageAccess.IsAuthorizedAsync<ChatPage>(ct);
                _denied = _manifests.Count == 0 && snapshot.McpEntries.OfType<McpCapabilityEntry>().Any(e => e.Origin != McpCatalogSourceKind.ExternalClient);
                _error = null;
                _captured = DateTimeOffset.UtcNow;
                _snapshot = snapshot;
                Project();
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsRetired) { }
        finally { _loading = false; }
    }

    private void Project()
    {
        if (_snapshot is null) return;
        _endpoint = Endpoint ?? (View == "diff" ? _manifests.Keys.FirstOrDefault() : null) ?? "";
        _manifest = _manifests.GetValueOrDefault(_endpoint);
        if (_manifest is not null) _endpoint = _manifests.Keys.Single(k => k.Equals(_endpoint, StringComparison.OrdinalIgnoreCase));
        _compareTo = _manifests.Keys.FirstOrDefault(e => e != _endpoint && e == Against) ?? _manifests.Keys.FirstOrDefault(e => e != _endpoint);
        _target = View == "diff" && _manifest is not null && _compareTo is not null ? _manifests[_compareTo] : null;
        if (!ReferenceEquals(_lastExport, _manifest))
        {
            _export = _manifest is null ? null : "data:application/json;base64," + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(_manifest, JsonSerializerOptions.Web));
            _lastExport = _manifest;
        }
        // Keep schema serialization and structural diffs off the search and keyboard-selection paths.
        if (!ReferenceEquals(_catalog.Snapshot, _snapshot) || _catalog.Endpoint != _endpoint || !ReferenceEquals(_catalog.Target, _target))
        {
            _catalog = (_snapshot, _endpoint, _target);
            _all = _manifest is null ? (_endpoint.Length == 0 ? ToolDirectory.Assistant(_snapshot).ToArray() : [])
                : _target is null ? ToolDirectory.Project(_snapshot, _endpoint, _manifest)
                    .OrderBy(t => t.State switch { "Enabled" => 0, "Paused" => 1, _ => 2 }).ToArray()
                : _manifest.CompareTo(_target).Select(ToolDirectory.Difference).ToArray();
        }
        _visible = _all.Where(t => (Origin is null || t.Origin == Origin) && (State is null || t.State == State) &&
            (Source is null || t.Owner == Source) && (string.IsNullOrWhiteSpace(Query) || t.Matches(Query.Trim()))).ToArray();
        var index = Array.FindIndex(_visible, t => t.Id == Selected);
        var filters = (_endpoint, Source, State, Origin, Query, _target?.Endpoint);
        if (_filters != filters)
        {
            _filters = filters;
            _limit = PageSize;
        }
        _limit = Math.Max(_limit, index + 1);
        _selected = index >= 0 ? _visible[index] : _visible.FirstOrDefault();
        _bands = Bands();
    }

    private sealed record Band(string Origin, string Outcome, string Path, string Start, string End, string Width, bool Highlighted, bool Filtered);
    private Band[] _bands = [];

    private Band[] Bands()
    {
        if (_all.Length == 0) return [];
        // For a large catalog use weighted bands per (source, outcome) to bound the SVG.
        var groups = _all.GroupBy(t => t.Origin).SelectMany(g => g.GroupBy(t => t.State)).ToArray();
        var result = new List<Band>();
        var source = 0;
        var destination = new Dictionary<string,int>();
        foreach (var outcome in _all.GroupBy(t => t.State))
            destination[outcome.Key] = destination.Count == 0 ? 0 : _all.Count(t => destination.ContainsKey(t.State));
        var scale = Math.Min(150d / _all.Length, 24);
        var offset = (160 - scale * _all.Length) / 2;
        foreach (var group in groups)
        {
            var items = group.ToArray();
            var step = _all.Length > 80 ? items.Length : 1;
            for (var i = 0; i < items.Length; i += step)
            {
                var row = items[i];
                var y1 = offset + (source + step / 2d) * scale;
                var y2 = offset + (destination[row.State] + step / 2d) * scale;
                var width = Math.Clamp(scale * step * .8, .6, step == 1 ? 7 : 48);
                result.Add(new(row.Origin, row.State, FormattableString.Invariant($"M6 {y1:F2} C245 {y1:F2} 255 {y2:F2} 494 {y2:F2}"),
                    FormattableString.Invariant($"M0 {y1:F2}h6"), FormattableString.Invariant($"M494 {y2:F2}h6"),
                    FormattableString.Invariant($"{width:F2}"), step == 1 ? row == _selected : _selected is not null && items.Contains(_selected),
                    (Origin != null && row.Origin != Origin) || (State != null && row.State != State)));
                source += step;
                destination[row.State] += step;
            }
        }
        return result.ToArray();
    }

    private static string LabelKey(string value) => value switch
    {
        "Native" => "Directory:Native",
        "External" => "Directory:External",
        "Local" => "Directory:Local",
        "Skill" => "Directory:Skill",
        "Operation" => "Directory:Operation",
        "Facade" => "Directory:Facade",
        "Server" => "Directory:Server",
        "Enabled" => "Directory:Enabled",
        "Paused" => "Directory:Paused",
        "Omitted" => "Directory:Omitted",
        "Added" => "Directory:Added",
        "Removed" => "Directory:Removed",
        "Changed" => "Directory:Changed",
        _ => "Directory:Unknown"
    };

    private static string DecisionKey(ToolDisposition disposition) => disposition switch
    {
        ToolDisposition.Published => "Directory:PublishState",
        ToolDisposition.NotSelected => "Directory:NotSelected",
        ToolDisposition.Excluded => "Directory:Excluded",
        ToolDisposition.ExcludedByTrait => "Directory:ExcludedByTrait",
        ToolDisposition.Disabled => "Directory:Disabled",
        ToolDisposition.MissingModule => "Directory:MissingModule",
        ToolDisposition.NoPublicBinding => "Directory:NoPublicBinding",
        ToolDisposition.InactiveRole => "Directory:InactiveRole",
        ToolDisposition.UnsupportedInput => "Directory:UnsupportedInput",
        ToolDisposition.UnsupportedOutput => "Directory:UnsupportedOutput",
        _ => "Directory:Unknown"
    };

    private void OpenStep(string session, ChatExecutionStep step) =>
        Navigation.NavigateTo($"{WorkbenchRoutes.AIChat.TrimStart('/')}?session={Uri.EscapeDataString(session)}&view=trajectory&step={Uri.EscapeDataString("step:" + step.Id)}");

    private string Route(params (string Name, object? Value)[] changes) =>
        Navigation.GetUriWithQueryParameters(changes.ToDictionary(x => x.Name, x => x.Value));
    private string Scope(string? endpoint, string? view = null, string? against = null) =>
        Route(("endpoint", string.IsNullOrEmpty(endpoint) ? null : endpoint), ("view", view), ("against", against), ("tool", null), ("tab", null),
              ("q", null), ("state", null), ("origin", null), ("source", null));
    private string Filter(string key, string? value) => Route((key, value), ("tool", null), ("tab", null));
    private void Search(ChangeEventArgs e) => Navigation.NavigateTo(Filter("q", string.IsNullOrWhiteSpace(e.Value?.ToString()) ? null : e.Value.ToString()), replace: true);
    private async Task Pick(DirectoryTool row)
    {
        Navigation.NavigateTo(Route(("tool",row.Id)), replace:true);
        await _detail.FocusAsync();
    }
    private async Task Move(KeyboardEventArgs e, DirectoryTool row)
    {
        var i = Array.IndexOf(_visible, row);
        var next = e.Key switch { "ArrowUp" => i - 1, "ArrowDown" => i + 1, "Home" => 0, "End" => _visible.Length - 1, _ => i };
        if (next == i || next < 0 || next >= _visible.Length) return;
        var target = _visible[next];
        _limit = Math.Max(_limit, next + 1);
        Navigation.NavigateTo(Route(("tool",target.Id)), replace:true);
        StateHasChanged();
        if (_buttons.TryGetValue(target.Id, out var button)) await button.FocusAsync();
    }

    private ValueTask Back() => _selected is not null && _buttons.TryGetValue(_selected.Id, out var button)
        ? button.FocusAsync() : _list.FocusAsync();

    public ValueTask DisposeAsync() => _lifetime.RetireAsync();
}
