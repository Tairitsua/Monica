using Monica.UI.Shell.Support;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Monica.BuildingBlocks.Facades;
using Monica.BuildingBlocks.Models;
using Monica.Core.Results;
using Monica.BuildingBlocks.UI.Localization;
using Monica.BuildingBlocks.UI.Pages;
using Monica.BuildingBlocks.UI.UIBuildingBlocks.State;
using Monica.UI.Hosting;
using Monica.UI.Primitives;
using Monica.UI.Shared.Components.Visual;
using Monica.UI.Shared.Services;

namespace Monica.BuildingBlocks.UI.UIBuildingBlocks.Components;

public partial class EnumInfoViewer : IAsyncDisposable
{
    private const string SCRIPT_PATH = "_content/Monica.BuildingBlocks.UI/UIBuildingBlocks/enumInfoViewer.js";

    [Inject] private BuildingBlocksFacade Facade { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private MoTimeFormatter Time { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private UIBrowserLifetime BrowserLifetime { get; set; } = default!;
    [Inject] private ILogger<EnumInfoViewer> Logger { get; set; } = default!;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<string> _pendingLocations = [];
    private EnumReferenceDesk? _desk;
    private EnumReferenceQuery _route = EnumReferenceQuery.Empty;
    private Task _refresh = Task.CompletedTask;
    private Task _interop = Task.CompletedTask;
    private MoElementModule? _module;
    private ElementReference _root;
    private bool _busy;
    private bool _failed;
    private bool _interopFailed;
    private bool _disposed;
    private bool _reveal;
    private string? _focus;
    // The DOM keeps the typing draft. Apply field values only on mount, Clear, and browser navigation.
    private string _initialSearchText = string.Empty;
    private string? _restoreSearchText;

    private string StatusText => (_desk, _failed, _busy) switch
    {
        (null, _, true) => L["EnumInfoViewer:Status:Loading"],
        (null, _, false) => L["EnumInfoViewer:Status:Failed"],
        (_, true, _) => L["EnumInfoViewer:Status:Stale"],
        ({ EnumCount: 0 }, _, _) => L["EnumInfoViewer:Status:Empty"],
        _ => L["EnumInfoViewer:Status:Ready"]
    };

    private MoVisualRole StatusRole => (_desk, _failed, _busy) switch
    {
        (null, _, true) => MoVisualRole.Info,
        (null, _, false) => MoVisualRole.Error,
        (_, true, _) => MoVisualRole.Warning,
        ({ EnumCount: 0 }, _, _) => MoVisualRole.Neutral,
        _ => MoVisualRole.Success
    };

    protected override Task OnInitializedAsync()
    {
        _route = ReadQuery(Navigation.Uri);
        _initialSearchText = _route.Text;
        Navigation.LocationChanged += LocationChanged;
        return RefreshAsync();
    }

    private Task RefreshAsync()
    {
        if (_disposed || _busy)
        {
            return Task.CompletedTask;
        }

        return _refresh = LoadAsync(_lifetime.Token);
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        _busy = true;
        await Task.Yield();
        try
        {
            var result = await Facade.GetEnumReferenceAsync(cancellationToken);
            if (_disposed)
            {
                return;
            }

            _failed = !result.IsSuccess() || result.Data is null;
            if (!_failed && result.Data is { } snapshot)
            {
                var pane = _desk?.Pane;
                if (_desk is null)
                {
                    _restoreSearchText = _route.Text;
                }
                var desk = new EnumReferenceDesk(snapshot);
                desk.Restore(_route);
                desk.Pane = pane ?? desk.Pane;
                _desk = desk;
                RequestReveal();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            _busy = false;
        }
    }

    private void SearchChanged(ChangeEventArgs args)
    {
        _desk!.ChangeSearch(args.Value?.ToString() ?? string.Empty);
        PublishSelection(replace: true);
    }

    private void ClearSearch()
    {
        _desk!.ChangeSearch(string.Empty);
        _restoreSearchText = string.Empty;
        PublishSelection(replace: true, focus: "search");
    }

    private void StepMatch(bool previous)
    {
        _desk!.Step(previous);
        PublishSelection();
    }

    private void SelectAssembly(int index)
    {
        _desk!.SelectAssembly(index);
        PublishSelection(focus: nameof(EnumReferencePane.Enums));
    }

    private void SelectEnum(int index)
    {
        _desk!.SelectEnum(index);
        PublishSelection(focus: nameof(EnumReferencePane.Values));
    }

    private void SelectLargestAssembly()
    {
        _desk!.SelectLargestAssembly();
        PublishSelection();
    }

    private void ShowPane(EnumReferencePane pane)
    {
        _desk!.Pane = pane;
        RequestReveal();
    }

    private void PublishSelection(bool replace = false, string? focus = null)
    {
        _route = _desk!.Query;
        var uri = Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["q"] = _route.Text.Length > 0 ? _route.Text : null,
            ["assembly"] = _route.Assembly,
            ["enum"] = _route.Enum,
            ["member"] = _route.Member
        });
        if (!string.Equals(uri, Navigation.Uri, StringComparison.Ordinal))
        {
            // Acknowledge each local write once. Back and Forward can then revisit the same entry normally.
            var entry = Guid.NewGuid().ToString("N");
            _pendingLocations.Add(entry);
            Navigation.NavigateTo(uri, new NavigationOptions { ReplaceHistoryEntry = replace, HistoryEntryState = entry });
        }
        RequestReveal(focus);
    }

    private void LocationChanged(object? sender, LocationChangedEventArgs args)
    {
        var pagePath = Navigation.ToAbsoluteUri(UIBuildingBlocksEnumsPage.PAGE_URL.TrimStart('/')).AbsolutePath;
        if (!string.Equals(new Uri(args.Location).AbsolutePath.TrimEnd('/'), pagePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = InvokeAsync(() =>
        {
            if (_disposed || (args.HistoryEntryState is { } entry && _pendingLocations.Remove(entry)) ||
                args.Location != Navigation.Uri)
            {
                return;
            }

            var query = ReadQuery(args.Location);
            if (query != _route)
            {
                _route = query;
                _desk?.Restore(query);
                _restoreSearchText = query.Text;
                RequestReveal();
                StateHasChanged();
            }
        });
    }

    private static EnumReferenceQuery ReadQuery(string location)
    {
        var values = QueryHelpers.ParseQuery(new Uri(location).Query);
        return new EnumReferenceQuery(values.GetValueOrDefault("q").FirstOrDefault() ?? string.Empty,
            values.GetValueOrDefault("assembly").FirstOrDefault(), values.GetValueOrDefault("enum").FirstOrDefault(), values.GetValueOrDefault("member").FirstOrDefault());
    }

    private string SearchStatus(EnumReferenceDesk desk) => desk.Terms.Count == 0
        ? L["EnumInfoViewer:Search:Idle"]
        : desk.MatchCount == 0
            ? L.GetCountText(BuildingBlocksCountText.Match, 0)
            : L["EnumInfoViewer:Search:Progress", desk.MatchNumber, desk.MatchCount];

    private static string MemberList(EnumReferenceType type) => string.Join('\n', type.Members.Select(member =>
        $"{member.Name} // {EnumReferenceDesk.GetDescription(member, CultureInfo.CurrentUICulture).Text}"));

    private static string Pressed(bool pressed) => pressed ? "true" : "false";

    private void RequestReveal(string? focus = null)
    {
        _focus = focus;
        _reveal = true;
    }

    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed || _interopFailed || (!firstRender && !_reveal))
        {
            return Task.CompletedTask;
        }

        return _interop = SynchronizeBrowserAsync(_interop);
    }

    private async Task SynchronizeBrowserAsync(Task previous)
    {
        await previous;
        if (_disposed || _interopFailed)
        {
            return;
        }

        try
        {
            if (_module is null)
            {
                _module = new MoElementModule(JS, $"./{Assets[SCRIPT_PATH]}", BrowserLifetime.Closed, JsModuleSession.DocumentResolver);
                await _module.InvokeVoidAsync("attachSearchKeys", _root);
            }

            if (!_disposed && _reveal)
            {
                var focus = _focus;
                var searchText = _restoreSearchText;
                _focus = null;
                _restoreSearchText = null;
                _reveal = false;
                await _module.InvokeVoidAsync("revealSelection", _root, focus, searchText);
            }
        }
        catch (JSException exception)
        {
            _interopFailed = true;
            Logger.LogWarning(exception, "Could not initialize enum reference keyboard navigation or scrolling.");
        }
    }

    /// <summary>Cancels and drains the metadata query and releases the browser module.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Navigation.LocationChanged -= LocationChanged;
        _lifetime.Cancel();
        try
        {
            // The render task still observes pending effects. A closing document cannot acknowledge a second wait.
            if (_module is not null) await _module.DisposeAsync();
            await _refresh;
        }
        finally
        {
            _lifetime.Dispose();
        }
    }
}
