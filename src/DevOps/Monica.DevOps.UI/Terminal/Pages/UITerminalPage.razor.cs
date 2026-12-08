using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Monica.DevOps.Localization;
using Monica.DevOps.UI.Localization;
using Monica.DevOps.UI.Terminal.Components;
using Monica.DevOps.Terminal.Models;
using Monica.DevOps.UI.Terminal.State;
using MudBlazor;

namespace Monica.DevOps.UI.Terminal.Pages;

/// <summary>The host-local terminal workbench and its URL-addressable evidence views.</summary>
public partial class UITerminalPage
{
    /// <summary>The Terminal page route.</summary>
    public const string PAGE_URL = "/ui/terminal";

    private static readonly string[] FilterStreams = [TerminalTranscriptView.ALL, .. TerminalTranscriptView.Streams];
    private static readonly string[] ShellExamples = ["pwd", "ls -lh", "dotnet --info", "cd ..", "df -h ."];
    private static readonly string[] PowerShellExamples = ["Get-Location", "Get-ChildItem", "dotnet --info", "cd ..", "Get-PSDrive -PSProvider FileSystem"];
    private static readonly string[] CommandPromptExamples = ["echo %CD%", "dir", "dotnet --info", "cd .."];
    private static readonly DialogOptions SessionDialogOptions = new()
    {
        CloseOnEscapeKey = true, BackdropClick = true, FullWidth = true, MaxWidth = MaxWidth.Small
    };

    [SupplyParameterFromQuery(Name = "session")] private string? SessionQuery { get; set; }
    [SupplyParameterFromQuery(Name = "stream")] private string? StreamQuery { get; set; }
    [SupplyParameterFromQuery(Name = "q")] private string? SearchQuery { get; set; }
    [SupplyParameterFromQuery(Name = "sheet")] private string? SheetQuery { get; set; }
    [SupplyParameterFromQuery(Name = "historyQ")] private string? HistoryQuery { get; set; }

    [Inject] private IStringLocalizer<TerminalUIResource> L { get; set; } = null!;
    [Inject] private IStringLocalizer<TerminalResource> RuntimeLocalizer { get; set; } = null!;

    private TerminalVisitController _visit = null!;
    private TerminalCommandComposer? _composer;
    private TerminalTranscript? _transcript;
    private TerminalTranscriptView? _view;
    private IDialogReference? _dialog;
    private Task? _retirement;
    private string? _locationSession, _renderedSession, _sheet;
    private string _stream = TerminalTranscriptView.ALL, _search = string.Empty, _historySearch = string.Empty;
    private TerminalOutputLine? _selectedTurn, _jumpRequested, _followAnchor;
    private Exception? _loggedNotification;
    private bool _compact = true, _inlineHistory, _timestamps = true, _wrapLines = true;
    private bool _followPaused, _presentingDialog, _disposed;

    /// <inheritdoc />
    protected override void OnInitialized() =>
        _visit = new(TerminalFacade, BrowserStorage, callback => InvokeAsync(callback), PublishVisitAsync);

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        if (_locationSession != SessionQuery)
        {
            _locationSession = SessionQuery;
            _visit.SetRouteSelection(SessionQuery);
        }

        _stream = FilterStreams.Contains(StreamQuery, StringComparer.Ordinal) ? StreamQuery! : TerminalTranscriptView.ALL;
        _search = SearchQuery ?? string.Empty;
        _sheet = SheetQuery is "host" or "history" or "result" or "current" or "failure" ? SheetQuery : null;
        _historySearch = HistoryQuery ?? string.Empty;
        ReconcileSession();
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed) return;
        if (firstRender)
        {
            await _visit.InitializeAsync();
            return;
        }

        if (_visit.NotificationError is { } error && !ReferenceEquals(error, _loggedNotification))
        {
            _loggedNotification = error;
            Logger.LogError(error, "Terminal visit publication failed");
        }

        if (_jumpRequested is { } frame && _transcript is { } transcript &&
            _view?.Lines.FirstOrDefault(line => ReferenceEquals(line.Turn?.FirstFrame, frame)) is { } target)
        {
            _jumpRequested = null;
            await transcript.JumpToLineAsync(target.Number);
        }

        if (_sheet is not null || _presentingDialog || _visit.TakeFocusIntent() is not { } intent) return;
        await _visit.RunPresentationAsync(async () =>
        {
            if (_disposed || _composer is null || !_visit.IsFocusIntentCurrent(intent)) return;
            try { await _composer.FocusAsync(); }
            catch (JSDisconnectedException) { }
        });
    }

    private Task PublishVisitAsync()
    {
        if (!_disposed)
        {
            ReconcileSession();
            StateHasChanged();
        }
        return Task.CompletedTask;
    }

    private void ReconcileSession()
    {
        if (_renderedSession == _visit.SelectedSessionId) return;
        _renderedSession = _visit.SelectedSessionId;
        _followPaused = false;
        _selectedTurn = _jumpRequested = _followAnchor = null;
    }

    private static IReadOnlyList<string> ExamplesFor(TerminalEnvironmentSnapshot environment)
    {
        if (environment.OperatingSystemFamily != "Windows") return ShellExamples;
        return string.Equals(TerminalPresentation.Leaf(environment.ShellPath), "cmd.exe", StringComparison.OrdinalIgnoreCase)
            ? CommandPromptExamples : PowerShellExamples;
    }

    private TerminalTranscriptView ReadTranscript(TerminalSessionSnapshot session)
    {
        if (_view is null || _view.SessionId != session.Id || _view.Revision != session.Revision ||
            _view.Stream != _stream || _view.Search != _search)
        {
            _view = new(session, _stream, _search, L);
            if (_selectedTurn is not null && !_view.Turns.Any(turn => ReferenceEquals(turn.FirstFrame, _selectedTurn)))
                _selectedTurn = _jumpRequested = null;
        }
        return _view;
    }

    private void Navigate(string? session, string? sheet, bool replace)
    {
        if (_disposed) return;
        var uri = Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["session"] = session,
            ["stream"] = _stream == TerminalTranscriptView.ALL ? null : _stream,
            ["q"] = _search.Length == 0 ? null : _search,
            ["sheet"] = sheet,
            ["historyQ"] = _historySearch.Length == 0 ? null : _historySearch
        });
        if (!string.Equals(uri, Navigation.Uri, StringComparison.Ordinal))
            Navigation.NavigateTo(uri, replace: replace);
    }

    private void ResetViewForSession(string? id)
    {
        _stream = TerminalTranscriptView.ALL;
        _search = _historySearch = string.Empty;
        Navigate(id, null, replace: false);
    }

    private async Task SelectSessionAsync(string id)
    {
        if (_visit.SelectedSessionId == id) return;
        await _visit.SelectSessionAsync(id);
        if (_visit.SelectedSessionId == id) ResetViewForSession(id);
    }

    private void UpdateFilter(string stream, string search)
    {
        (_stream, _search) = (stream, search);
        Navigate(_visit.SelectedSessionId, _sheet, replace: true);
    }

    private void ResetFilter() => UpdateFilter(TerminalTranscriptView.ALL, string.Empty);

    private void UpdateHistorySearch(string value)
    {
        _historySearch = value;
        Navigate(_visit.SelectedSessionId, _sheet, replace: true);
    }

    private void OpenSheet(string sheet) => Navigate(_visit.SelectedSessionId, sheet, replace: false);
    private void CloseSheet() => Navigate(_visit.SelectedSessionId, null, replace: false);

    private void ToggleHistory()
    {
        if (!_compact) _inlineHistory = !_inlineHistory;
        else if (_sheet == "history") CloseSheet();
        else OpenSheet("history");
    }

    private async Task ReuseAsync(string command)
    {
        if (!_visit.CanEditDraft) return;
        await _visit.LoadDraftAsync(command);
        Snackbar.Add(L["Messages:DraftLoaded"], Severity.Info);
    }

    private async Task ReuseFromSheetAsync(string command)
    {
        if (!_visit.CanEditDraft) return;
        CloseSheet();
        await ReuseAsync(command);
    }

    private async Task RefreshAsync()
    {
        await _visit.RefreshAsync();
        if (!_disposed && _visit.ReadFailure is null) Snackbar.Add(L["Messages:Refreshed"], Severity.Success);
    }

    private async Task ClearAsync()
    {
        await _visit.ClearOutputAsync();
        if (!_disposed && _visit.OperationFailure is null) Snackbar.Add(RuntimeLocalizer["Messages:OutputCleared"], Severity.Success);
    }

    private Task RunAsync(int seconds) => _visit.StartCommandAsync(seconds);

    private async Task CancelAsync(string sessionId, string commandId)
    {
        await _visit.CancelCommandAsync(sessionId, commandId);
        if (!_disposed && _visit.ActiveSession?.ActiveCommand is { CancellationRequested: true } command && command.CommandId == commandId)
            Snackbar.Add(L["Messages:CancelRequested"], Severity.Info);
    }

    private void JumpTurn(TerminalOutputLine? turn)
    {
        _selectedTurn = _jumpRequested = turn;
        if (turn is not null && _view?.Lines.Any(line => ReferenceEquals(line.Turn?.FirstFrame, turn)) != true)
            ResetFilter();
    }

    private void FollowChanged((string SessionId, bool Compact, bool Paused) state)
    {
        if (_disposed || _visit.ActiveSession is not { } session || state.SessionId != session.Id) return;
        _compact = state.Compact;
        if (_followPaused != state.Paused)
            _followAnchor = state.Paused ? session.Output.LastOrDefault() : null;
        _followPaused = state.Paused;
    }

    private bool HasUnseen(TerminalSessionSnapshot session) => _followPaused && !session.Output.IsEmpty &&
        !ReferenceEquals(session.Output[^1], _followAnchor);

    private Task RevealLatestAsync() => _transcript?.RevealLatestAsync() ?? Task.CompletedTask;

    private Task NewSessionAsync()
    {
        if (_visit.Environment is not { } environment) return Task.CompletedTask;
        var directory = _visit.ActiveSession?.WorkingDirectory ?? environment.DefaultWorkingDirectory;
        return PresentDialogAsync<TerminalNewSessionDialog>(L["Dialogs:NewTitle"], new DialogParameters<TerminalNewSessionDialog>
        {
            { dialog => dialog.DefaultDirectory, environment.DefaultWorkingDirectory },
            { dialog => dialog.InitialDirectory, directory }
        }, async data =>
        {
            if (data is not TerminalSessionCreateRequest request) return;
            var previous = _visit.SelectedSessionId;
            await _visit.CreateSessionAsync(request);
            if (!_disposed && _visit.SelectedSessionId is { } id && id != previous)
            {
                ResetViewForSession(id);
                Snackbar.Add(L["Messages:SessionCreated"], Severity.Success);
            }
        });
    }

    private Task CloseSessionAsync(TerminalSessionSnapshot session) =>
        PresentDialogAsync<TerminalCloseSessionDialog>(L["Dialogs:CloseTitle", session.Name], new DialogParameters<TerminalCloseSessionDialog>
        {
            { dialog => dialog.Session, session },
            { dialog => dialog.IsLast, _visit.Sessions.Count == 1 }
        }, async data =>
        {
            if (data is not string id || _visit.SelectedSessionId != id) return;
            await _visit.CloseSessionAsync(id);
            if (!_disposed && _visit.SelectedSessionId != id)
            {
                ResetViewForSession(_visit.SelectedSessionId);
                Snackbar.Add(RuntimeLocalizer["Messages:SessionClosed"], Severity.Success);
            }
        });

    private Task PresentDialogAsync<T>(string title, DialogParameters<T> parameters, Func<object?, Task> accepted) where T : ComponentBase
    {
        if (_presentingDialog || !_visit.CanChangeSession) return Task.CompletedTask;
        _presentingDialog = true;
        return _visit.RunPresentationAsync(async () =>
        {
            DialogResult? result;
            try
            {
                _dialog = await Dialogs.ShowAsync<T>(title, parameters, SessionDialogOptions);
                if (_disposed) _dialog.Close();
                result = await _dialog.Result;
            }
            finally
            {
                _dialog = null;
                _presentingDialog = false;
            }
            if (!_disposed && result is { Canceled: false }) await accepted(result.Data);
        });
    }

    /// <summary>Retires this view and its presentation work while admitted commands remain host-owned.</summary>
    public ValueTask DisposeAsync() => new(_retirement ??= RetireAsync());

    private async Task RetireAsync()
    {
        _disposed = true;
        _dialog?.Close();
        try
        {
            var transcript = _transcript?.DisposeAsync().AsTask() ?? Task.CompletedTask;
            await Task.WhenAll(transcript, _visit.DisposeAsync().AsTask());
        }
        catch (JSDisconnectedException) { }
    }
}
