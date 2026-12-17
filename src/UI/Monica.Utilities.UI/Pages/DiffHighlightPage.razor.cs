using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.JSInterop;
using Monica.UI.Shared.Services;
using Monica.UI.UIDiffHighlight.Facades;
using Monica.UI.UIDiffHighlight.Models;
using Monica.UI.UIDiffHighlight.State;
using Monica.Utilities.UI.UIDiffHighlight.State;

namespace Monica.Utilities.UI.Pages;

public partial class DiffHighlightPage : IAsyncDisposable
{
    /// <summary>The route for the interactive comparison workbench.</summary>
    public const string DIFF_HIGHLIGHT_URL = "/diff-highlight-debug";

    private static readonly EDiffHighlightMode[] Modes =
        [EDiffHighlightMode.Character, EDiffHighlightMode.Line, EDiffHighlightMode.Mixed];

    [Inject] private DiffHighlightFacade DiffHighlightFacade { get; set; } = null!;
    [Inject] private MoTimeFormatter UiTime { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;

    [SupplyParameterFromQuery(Name = "preset")] private string? Preset { get; set; }
    [SupplyParameterFromQuery(Name = "frame")] private string? Frame { get; set; }

    private readonly DiffHighlightPageState _state = new();
    private readonly string _visit = Guid.NewGuid().ToString("N");
    private readonly List<Task> _revealTasks = [];
    private DiffComparisonController _controller = null!;
    private DiffHighlightSpecimen? _specimen;
    private DiffComparisonEvidence? _accepted;
    private DiffHighlightResult? _result;
    private ElementReference _pageElement;
    private Task<IJSObjectReference>? _moduleImport;
    private long? _revealRevision;
    private bool _draftsOpen;
    private bool _rulesOpen;
    private bool _embedded;
    private bool _retired;
    private Task? _retirementTask;
    private DiffComparisonState Comparison => _controller.State;
    private int ActiveRules => (_state.Options.IgnoreWhitespace ? 1 : 0) + (_state.Options.IgnoreCase ? 1 : 0)
                               + (_state.Options.MaxCharacterDiffLength < 1000 ? 1 : 0);

    private bool IsSpecimen => _specimen is { } specimen &&
        (_state.OriginText == specimen.Original || _state.OriginText == specimen.Updated) &&
        (_state.NewText == specimen.Original || _state.NewText == specimen.Updated);

    private string DraftStatus => L[Comparison.IsBusy ? "DiffHighlightPage:Comparing"
        : Comparison.IsFailureCurrent ? "DiffHighlightPage:FailedDraft"
        : Comparison.IsAcceptedCurrent ? "DiffHighlightPage:CurrentDrafts" : "DiffHighlightPage:PendingDrafts"];

    protected override void OnInitialized()
    {
        _controller = DiffComparisonController.ForFacade(DiffHighlightFacade);
        var query = QueryHelpers.ParseQuery(new Uri(Navigation.Uri).Query);
        _draftsOpen = Value("drafts") == "1";
        _rulesOpen = Value("rules") == "1";
        _state.Options.IgnoreWhitespace = Value("ws") == "1";
        _state.Options.IgnoreCase = Value("ic") == "1";
        _state.Options.Mode = Value("mode") switch
        {
            "line" => EDiffHighlightMode.Line,
            "mixed" => EDiffHighlightMode.Mixed,
            _ => EDiffHighlightMode.Character
        };
        _state.Options.OutputFormat = Value("format") switch
        {
            "markdown" => EDiffOutputFormat.Markdown,
            "plaintext" => EDiffOutputFormat.PlainText,
            _ => EDiffOutputFormat.Html
        };
        if (int.TryParse(Value("cap"), out var limit) && limit is >= 100 and <= 1000)
            _state.Options.MaxCharacterDiffLength = limit;

        string? Value(string key) => query.TryGetValue(key, out var value) ? value.ToString() : null;
    }

    protected override Task OnParametersSetAsync()
    {
        _embedded = Frame == "embedded";
        var specimen = DiffHighlightSpecimen.Find(Preset);
        if (specimen == _specimen) return Task.CompletedTask;
        _specimen = specimen;
        return UseDraftsAsync(specimen.Original, specimen.Updated);
    }

    private void SetFrame(bool embedded) => Navigation.NavigateTo(
        Navigation.GetUriWithQueryParameter("frame", embedded ? "embedded" : null), replace: true);
    private void ToggleRules() => _rulesOpen = !_rulesOpen;
    private void ToggleDrafts() => _draftsOpen = !_draftsOpen;

    private Task SelectSpecimenAsync(DiffHighlightSpecimen specimen)
    {
        if (_specimen == specimen) return ReloadSpecimenAsync();
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter("preset", specimen.Id == "config" ? null : specimen.Id), replace: true);
        return Task.CompletedTask;
    }

    private Task ReloadSpecimenAsync() => UseDraftsAsync(_specimen!.Original, _specimen.Updated);
    private Task ClearDraftsAsync() => UseDraftsAsync(string.Empty, string.Empty);
    private Task SwapDraftsAsync() => UseDraftsAsync(_state.NewText, _state.OriginText);
    private Task ChangeOriginalAsync(string value) => UseDraftsAsync(value, _state.NewText);
    private Task ChangeUpdatedAsync(string value) => UseDraftsAsync(_state.OriginText, value);

    private Task UseDraftsAsync(string original, string updated)
    {
        _state.SetOriginText(original);
        _state.SetNewText(updated);
        return DraftChangedAsync();
    }

    private Task SetModeAsync(EDiffHighlightMode value) { _state.Options.Mode = value; return DraftChangedAsync(); }
    private Task SetFormatAsync(EDiffOutputFormat value) { _state.Options.OutputFormat = value; return DraftChangedAsync(); }
    private Task SetWhitespaceAsync(bool value) { _state.Options.IgnoreWhitespace = value; return DraftChangedAsync(); }
    private Task SetCaseAsync(bool value) { _state.Options.IgnoreCase = value; return DraftChangedAsync(); }
    private Task SetLimitAsync(int? value)
    {
        // Empty and incomplete numeric edits retain the last committed limit.
        if (value is null) return Task.CompletedTask;
        _state.Options.MaxCharacterDiffLength = Math.Clamp(value.Value, 100, 1000);
        return DraftChangedAsync();
    }

    private Task SetAutoAsync(bool value)
    {
        _state.AutoRefresh = value;
        return value && !Comparison.IsAcceptedCurrent ? RequestAsync(false) : Task.CompletedTask;
    }

    private Task DraftChangedAsync()
    {
        if (_retired) return Task.CompletedTask;
        _revealRevision = null;
        var changed = _controller.SetDraft(DiffComparisonInput.Capture(_state.OriginText, _state.NewText, _state.Options));
        return changed && _state.AutoRefresh ? RequestAsync(false) : Task.CompletedTask;
    }

    private Task CompareAsync() => Comparison.IsBusy ? Task.CompletedTask : RequestAsync(_draftsOpen);

    private async Task RequestAsync(bool reveal)
    {
        if (_retired) return;
        var requestedRevision = Comparison.DraftRevision;
        var work = _controller.RequestAsync();
        StateHasChanged();
        await work;
        if (_retired) return;
        var completed = Comparison;
        if (!ReferenceEquals(_accepted, completed.Accepted))
        {
            _accepted = completed.Accepted;
            _result = _accepted?.CreateResult();
        }
        if (reveal && completed.IsAcceptedCurrent && completed.Accepted?.Revision == requestedRevision)
            _revealRevision = requestedRevision;
        StateHasChanged();
    }

    private string? SourceLabel(string text, bool original)
    {
        var specimen = _specimen is { } current && Contains(current) ? current : DiffHighlightSpecimen.All.FirstOrDefault(Contains);
        if (specimen is null) return null;
        var isOriginal = specimen.Original == specimen.Updated ? original : text == specimen.Original;
        return isOriginal ? L[$"DiffHighlightPage:Presets:{specimen.Id}:Original"] : L[$"DiffHighlightPage:Presets:{specimen.Id}:Updated"];

        bool Contains(DiffHighlightSpecimen candidate) => text == candidate.Original || text == candidate.Updated;
    }

    private static string Pressed(bool value) => value ? "true" : "false";
    private static int LineCount(string text)
    {
        if (text.Length == 0) return 0;
        var count = 1;
        for (var index = 0; index < text.Length; index++)
            if (text[index] == '\n' || (text[index] == '\r' && (index + 1 == text.Length || text[index + 1] != '\n')))
                count++;
        return count;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_retired || _revealRevision is not { } revision || !Comparison.IsAcceptedCurrent || _accepted?.Revision != revision) return;
        _revealRevision = null;
        _revealTasks.RemoveAll(task => task.IsCompleted);
        var reveal = RevealAsync(revision);
        _revealTasks.Add(reveal);
        await reveal;
    }

    private async Task RevealAsync(long revision)
    {
        try
        {
            _moduleImport ??= JS.InvokeAsync<IJSObjectReference>("import", "./_content/Monica.Utilities.UI/UIDiffHighlight/diff-page.js").AsTask();
            var module = await _moduleImport;
            if (!_retired && Comparison.IsAcceptedCurrent && _accepted?.Revision == revision)
                await module.InvokeVoidAsync("revealAccepted", _pageElement, "diff-accepted-heading", revision.ToString(), _visit);
        }
        catch (JSDisconnectedException) { }
        catch (TaskCanceledException) { }
    }

    /// <summary>Drains admitted comparison and focus operations when the workbench is removed.</summary>
    public ValueTask DisposeAsync() => new(_retirementTask ??= RetireAsync());

    private async Task RetireAsync()
    {
        _retired = true;
        _revealRevision = null;
        try
        {
            await _controller.DisposeAsync();
            await Task.WhenAll(_revealTasks);
        }
        finally
        {
            if (_moduleImport is not null)
            {
                try { await (await _moduleImport).DisposeAsync(); }
                catch (JSDisconnectedException) { }
                catch (TaskCanceledException) { }
            }
        }
    }
}
