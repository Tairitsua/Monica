using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Monica.UI.Shared.Components.Visual;
using Monica.UI.UIDiffHighlight.Models;

namespace Monica.UI.UIDiffHighlight.Components;

public partial class DiffResultPresentation : IDisposable
{
    /// <summary>Accepted result. This component reads its projection and never mutates or recomputes it.</summary>
    [Parameter, EditorRequired] public DiffHighlightResult Result { get; set; } = null!;
    /// <summary>True lets the shell scroll the code; false bounds it to 38rem, or 26rem when embedded.</summary>
    [Parameter] public bool Continuous { get; set; }
    /// <summary>Use the compact control deck inside an owning page, dialog, or sheet.</summary>
    [Parameter] public bool Embedded { get; set; }
    /// <summary>Let a surrounding card own the border when rendering the embedded control deck.</summary>
    [Parameter] public bool Flush { get; set; }
    /// <summary>Shows the diagnostic workbench's provenance, comparison summary and search. Embedded workbenches use a compact summary.</summary>
    [Parameter] public bool Workbench { get; set; }
    /// <summary>Requests a new comparison from the owner when workbench evidence is stale. Unset hides the action.</summary>
    [Parameter] public EventCallback CompareRequested { get; set; }
    /// <summary>Optional maximum CSS height of the code viewport; applies to bounded readers.</summary>
    [Parameter] public string? MaxBodyHeight { get; set; }
    /// <summary>Whether the accepted evidence matches the current inputs. Defaults to true.</summary>
    [Parameter] public bool IsCurrent { get; set; } = true;
    /// <summary>Optional caption for current input evidence.</summary>
    [Parameter] public string? CurrentInputsLabel { get; set; }
    /// <summary>Optional caption for a retained result after its draft changed.</summary>
    [Parameter] public string? EarlierInputsLabel { get; set; }
    /// <summary>Whether both accepted inputs were empty.</summary>
    [Parameter] public bool InputsEmpty { get; set; }
    /// <summary>Optional local acceptance receipt. It is not backend history.</summary>
    [Parameter] public DateTimeOffset? ComparedAt { get; set; }
    /// <summary>Optional heading DOM id for standalone focus; otherwise the component supplies an id.</summary>
    [Parameter] public string? HeadingId { get; set; }
    /// <summary>Optional caller-owned actions placed in the standalone heading.</summary>
    [Parameter] public RenderFragment? Actions { get; set; }
    /// <summary>The initial layout. Changing this value resets the local reader layout.</summary>
    [Parameter] public EDiffViewMode ViewMode { get; set; } = EDiffViewMode.Unified;
    /// <summary>Optional name for the admitted original source.</summary>
    [Parameter] public string? OriginalLabel { get; set; }
    /// <summary>Optional name for the admitted updated source.</summary>
    [Parameter] public string? UpdatedLabel { get; set; }
    /// <summary>Optional path targets referring to the complete accepted source documents.</summary>
    [Parameter] public IReadOnlyList<DiffPathTarget>? PathTargets { get; set; }
    /// <summary>Optional path identity to reveal when the selection changes or new evidence is accepted.</summary>
    [Parameter] public string? SelectedPath { get; set; }
    /// <summary>Requests a new comparison at the chosen granularity. Unset omits the control.</summary>
    [Parameter] public EventCallback<EDiffHighlightMode> ModeChanged { get; set; }

    private static readonly EDiffLineType[] ChangeKinds = [EDiffLineType.Added, EDiffLineType.Deleted, EDiffLineType.Modified];
    private readonly string _defaultHeadingId = $"diff-result-{Guid.NewGuid():N}";
    private EDiffViewMode? _requestedView;
    private DiffHighlightResult? _previous;
    private IReadOnlyList<DiffPathTarget>? _previousPaths;
    private string? _requestedPath;
    private DiffReaderMap _map = null!;
    private EDiffViewMode _view = EDiffViewMode.Unified;
    private EDiffDisplayMode _display = EDiffDisplayMode.Compare;
    private readonly HashSet<int> _expandedGaps = [];
    private IReadOnlyList<(DiffPathTarget Target, int Index)> _paths = [];
    private IReadOnlyList<int> _matches = [];
    private DiffReaderMap.Hunk? _activeHunk;
    private EDiffLineType? _kind;
    private string? _activePath;
    private int? _focusedLine;
    private int? _pendingReveal;
    private bool _focusRevealedLine;
    private bool _wrap = true;
    private bool _showWhitespace;
    private bool _fold = true;
    private bool _searchOpen;
    private bool _focusSearch;
    private bool _focusSearchToggle;
    private bool _retired;
    private string _query = string.Empty;
    private int _matchPosition = -1;
    private ElementReference _body;
    private ElementReference _search;
    private ElementReference _searchToggle;

    private string EffectiveHeadingId => HeadingId ?? _defaultHeadingId;
    private bool IsHtml => Result.Options.OutputFormat == EDiffOutputFormat.Html;
    private string OldLabel => OriginalLabel ?? L["DiffViewer:OriginalContent"];
    private string NewLabel => UpdatedLabel ?? L["DiffViewer:NewContent"];
    private string? BodyStyle => MaxBodyHeight is null ? null : $"--diff-body-max: {MaxBodyHeight}";
    private int? ActiveMatch => _matchPosition >= 0 ? _matches[_matchPosition] : null;

    protected override void OnParametersSet()
    {
        if (_requestedView != ViewMode)
        {
            _requestedView = ViewMode;
            _view = ViewMode;
            _display = EDiffDisplayMode.Compare;
        }

        var newResult = !ReferenceEquals(_previous, Result);
        var pathToRestore = _requestedPath != SelectedPath ? SelectedPath : _activePath ?? SelectedPath;
        if (newResult)
        {
            _previous = Result;
            _map = new(Result);
            _expandedGaps.Clear();
            _activeHunk = null;
            _activePath = null;
            _focusedLine = null;
            _pendingReveal = null;
            _kind = null;
            UpdateMatches();
        }

        if (newResult || !ReferenceEquals(_previousPaths, PathTargets))
        {
            _previousPaths = PathTargets;
            _paths = PathTargets?.Select(target => (Target: target, Index: _map.Locate(target)))
                .Where(item => item.Index.HasValue)
                .Select(item => (item.Target, item.Index!.Value)).ToArray() ?? [];
        }

        if (newResult || _requestedPath != SelectedPath)
        {
            _requestedPath = SelectedPath;
            foreach (var path in _paths)
            {
                if (path.Target.Path != pathToRestore) continue;
                JumpToPath(path.Target.Path, path.Index);
                break;
            }
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        try
        {
            if (_focusSearch || _focusSearchToggle)
            {
                var input = _focusSearch ? _search : _searchToggle;
                _focusSearch = _focusSearchToggle = false;
                await input.FocusAsync(preventScroll: true);
            }

            if (_retired || _pendingReveal is not { } line) return;
            _pendingReveal = null;
            var focusLine = _focusRevealedLine;
            _focusRevealedLine = false;
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/Monica.UI.Console/js/diff-reader.js");
            if (!_retired && _pendingReveal is null)
                await module.InvokeVoidAsync("reveal", _body, line, focusLine);
        }
        catch (JSDisconnectedException)
        {
            // The browser has already retired the interactive circuit.
        }
    }

    private void ChooseLayout(EDiffViewMode view, EDiffDisplayMode display)
    {
        _view = view;
        _display = display;
        UpdateMatches();
    }

    private void JumpToPath(string path, int index)
    {
        if (!DiffReaderMap.ShowsLine(_map.Lines[index], _display))
            ChooseLayout(EDiffViewMode.Unified, EDiffDisplayMode.Compare);
        _activePath = path;
        _focusedLine = index;
        _activeHunk = _map.HunkAt(index);
        _pendingReveal = index;
    }

    private void FocusHunk(DiffReaderMap.Hunk hunk)
    {
        _activePath = null;
        _focusedLine = null;
        _activeHunk = hunk;
        _pendingReveal = VisibleLine(hunk);
    }

    private int? VisibleLine(DiffReaderMap.Hunk hunk)
    {
        for (var index = hunk.Lines.Start; index < hunk.Lines.End; index++)
        {
            var line = _map.Lines[index];
            if ((_kind is null || line.Type == _kind) && DiffReaderMap.ShowsLine(line, _display))
                return index;
        }

        return null;
    }

    private void FilterKind(EDiffLineType? kind)
    {
        _kind = _kind == kind ? null : kind;
        if (_activeHunk is { } hunk && VisibleLine(hunk) is null)
        {
            _activeHunk = null;
            _activePath = null;
            _focusedLine = null;
        }
    }

    private void StepHunk(int direction)
    {
        var sequence = direction > 0 ? _map.Hunks : _map.Hunks.Reverse();
        var current = _activeHunk?.Number ?? (direction > 0 ? 0 : _map.Hunks.Count + 1);
        var candidates = sequence.Where(hunk => VisibleLine(hunk).HasValue).ToArray();
        var next = candidates.FirstOrDefault(hunk => direction * (hunk.Number - current) > 0)
            ?? candidates.FirstOrDefault();
        if (next is not null) FocusHunk(next);
    }

    private void NavigateKeys(KeyboardEventArgs args)
    {
        if (args.CtrlKey || args.MetaKey || args.AltKey) return;
        if (args.Key is "[" or "]") StepHunk(args.Key == "[" ? -1 : 1);
        if (args.Key is "ArrowLeft" or "ArrowRight") StepHunk(args.Key == "ArrowLeft" ? -1 : 1);
        if (args.Key == "Escape")
        {
            _activeHunk = null;
            _activePath = null;
            _focusedLine = null;
        }
        if (args.Key is "Home" or "End")
        {
            _activeHunk = null;
            StepHunk(args.Key == "Home" ? 1 : -1);
        }
    }

    private void ExpandGap(int start)
    {
        _expandedGaps.Add(start);
        _pendingReveal = start;
        _focusRevealedLine = true;
    }

    private void ToggleSearch()
    {
        _searchOpen = !_searchOpen;
        if (_searchOpen) _focusSearch = true;
        else
        {
            _focusSearchToggle = true;
            SetSearch(string.Empty);
        }
    }

    private void ClearSearch()
    {
        if (!Workbench) { ToggleSearch(); return; }
        SetSearch(string.Empty);
        _focusSearch = true;
    }

    private void SetSearch(string query)
    {
        _query = query;
        UpdateMatches();
        if (_matches.Count > 0) JumpToMatch(0);
    }

    private void UpdateMatches()
    {
        _matches = string.IsNullOrWhiteSpace(_query) ? [] : _map.Search(_query, _display).ToArray();
        _matchPosition = _matches.Count == 0 ? -1 : 0;
    }

    private void StepSearch(int direction)
    {
        if (_matches.Count == 0) return;
        JumpToMatch((_matchPosition + direction + _matches.Count) % _matches.Count);
    }

    private void JumpToMatch(int position)
    {
        _matchPosition = position;
        _pendingReveal = _matches[position];
    }

    private void SearchKeys(KeyboardEventArgs args)
    {
        if (args.Key == "Enter") StepSearch(args.ShiftKey ? -1 : 1);
        if (args.Key == "Escape")
        {
            if (_query.Length > 0) SetSearch(string.Empty);
            else if (!Workbench) ToggleSearch();
        }
    }

    private string HunkLabel(DiffReaderMap.Hunk hunk)
    {
        var lines = hunk.Lines;
        var first = _map.Lines[lines.Start];
        var last = _map.Lines[lines.End - 1];
        var start = first.NewLineNumber > 0 ? first.NewLineNumber : first.OldLineNumber;
        var end = last.NewLineNumber > 0 ? last.NewLineNumber : last.OldLineNumber;
        return L["DiffViewer:HunkLines", hunk.Number, start, end];
    }

    private static string FlexWeight(int lines) => $"flex-grow: {lines.ToString(CultureInfo.InvariantCulture)}";

    private static string ChangeMark(EDiffLineType kind) => kind switch
    {
        EDiffLineType.Added => "+",
        EDiffLineType.Deleted => "−",
        _ => "~"
    };

    private static MoVisualRole KindRole(EDiffLineType kind) => kind switch
    {
        EDiffLineType.Added => MoVisualRole.Success,
        EDiffLineType.Deleted => MoVisualRole.Error,
        _ => MoVisualRole.Warning
    };

    /// <summary>Retires pending focus and scroll requests when the owning surface closes.</summary>
    public void Dispose() => _retired = true;
}
