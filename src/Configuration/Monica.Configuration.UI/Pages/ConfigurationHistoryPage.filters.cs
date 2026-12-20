using System.Globalization;
using Microsoft.AspNetCore.Components;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;

namespace Monica.Configuration.UI.Pages;

public partial class ConfigurationHistoryPage
{
    [SupplyParameterFromQuery(Name = "groupId")] private string? GroupId { get; set; }
    [SupplyParameterFromQuery(Name = "target")] private string? Target { get; set; }
    [SupplyParameterFromQuery(Name = "from")] private string? From { get; set; }
    [SupplyParameterFromQuery(Name = "to")] private string? To { get; set; }
    [SupplyParameterFromQuery(Name = "tab")] private string? PreviousLedger { get; set; }
    [SupplyParameterFromQuery(Name = "view")] private string? View { get; set; }
    private string? Ledger => View ?? PreviousLedger;
    [SupplyParameterFromQuery(Name = "selected")] private string[]? SelectedIds { get; set; }
    private HashSet<string> Selection => new(SelectedIds ?? [], StringComparer.OrdinalIgnoreCase);
    private ConfigurationValueHistory[] SelectedRecords => _history.Where(r => Selection.Contains(r.HistoryId)).ToArray();
    private int MonicaRows => _history.Count(r => r.TargetKind != ConfigurationMutationTargetKind.ManagedJsonFile);
    private static readonly (int Days, string Key)[] DatePresets = [(0, "Console:History:All"), (1, "Console:History:Today"), (7, "Console:History:Week"), (30, "Console:History:Month")];
    private DateTime HostToday => TimeDisplay.ToDisplayTime(DateTimeOffset.UtcNow).Date;
    private int? ActivePreset => _fromDate is null && _toDate is null ? 0 :
        _fromDate is { } from && _toDate == HostToday ? (HostToday - from).Days + 1 : null;
    private static DateTime? ReadDate(string? value) => DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private Task SetDatePresetAsync(int days)
    {
        _fromDate = days == 0 ? null : HostToday.AddDays(1 - days);
        _toDate = days == 0 ? null : HostToday;
        return ApplyScopeAsync();
    }

    private CancellationTokenSource? _pathDelay;

    private Task DebouncePathAsync()
    {
        _pathDelay?.Cancel();
        return _operations.RunAsync(async token =>
        {
            using var delay = CancellationTokenSource.CreateLinkedTokenSource(token);
            _pathDelay = delay;
            try { await Task.Delay(350, delay.Token); }
            catch (OperationCanceledException) when (delay.IsCancellationRequested) { return; }
            finally { if (_pathDelay == delay) _pathDelay = null; }
            if (!token.IsCancellationRequested) await ApplyScopeAsync();
        });
    }

    private Task ApplyScopeAsync()
    {
        _pathDelay?.Cancel();
        var next = NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["definitionKey"] = string.IsNullOrWhiteSpace(_definitionKey) ? null : _definitionKey,
            ["path"] = string.IsNullOrWhiteSpace(_pathText) ? null : _pathText.Trim(),
            ["target"] = _targetFilter == TARGET_FILTER_ALL ? null : _targetFilter,
            ["from"] = _fromDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["to"] = _toDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["selected"] = null
        });
        if (NavigationManager.Uri == next) return LoadAsync();
        NavigationManager.NavigateTo(next, replace: true);
        return Task.CompletedTask;
    }

    private void SelectLedger(int tab)
    {
        var view = tab switch { 1 => "groups", 2 => "snapshots", _ => (string?)null };
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["view"] = view, ["tab"] = null, ["originId"] = null, ["targetId"] = null,
            ["comparison"] = null, ["changes"] = null, ["q"] = null
        }), replace: true);
    }

    private void ToggleRow(ConfigurationHistoryDisplayRow row)
    {
        var selected = Selection;
        var ids = row.Rows.Select(r => r.HistoryId).ToArray();
        if (ids.All(selected.Contains)) selected.ExceptWith(ids);
        else selected.UnionWith(ids);
        NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameters(new Dictionary<string, object?> { ["selected"] = selected.ToArray() }), replace: true);
    }

    private void ClearSelection() => NavigationManager.NavigateTo(NavigationManager.GetUriWithQueryParameter("selected", (string?)null), replace: true);
    private Task RollbackSelectionAsync() => RollbackRowsAsync(SelectedRecords);
}
