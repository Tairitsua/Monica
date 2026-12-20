using Microsoft.AspNetCore.Components;
using Monica.AI.RAG.Facades;
using Monica.AI.RAG.Models;
using Monica.AI.UI.Shared.Support;
using Monica.Core.Results;
using static Monica.AI.UI.Shared.Support.KnowledgeRetrievalRoutes;

namespace Monica.AI.UI.Pages;

public partial class RAGChunkersPage
{
    public const string PAGE_URL = CHUNKERS;
    [Inject] private ChunkerFacade Chunkers { get; set; } = null!;

    /// <summary>Persisted extension and target selections in the routing board.</summary>
    [SupplyParameterFromQuery(Name = "route")] public string[]? RoutingDrafts { get; set; }
    /// <summary>Primary chunker used when submitting the boundary test.</summary>
    [SupplyParameterFromQuery(Name = "primary")] public string? SelectedChunker { get; set; }
    /// <summary>Set to zero to hide the alternate ruler.</summary>
    [SupplyParameterFromQuery(Name = "compare")] public string? CompareMode { get; set; }
    /// <summary>Selected chunk index in the inline reader and evidence sheet.</summary>
    [SupplyParameterFromQuery(Name = "focus")] public int? FocusedChunk { get; set; }

    private static readonly string[] Columns = ["colChkName", "colChkDesc", "colChkExts", "colChkPolicy", "colChkRoutes"];
    private static readonly string[] Samples = ["rag", "approach", "minimal"];
    private readonly Dictionary<string, Result<ChunkerRoutingChangePreview>> _previews = new(StringComparer.OrdinalIgnoreCase);
    private string[]? _loadedDrafts;
    private long _previewGeneration;
    private string _source = "", _documentName = "rag-architecture.md";
    private string? _testError;
    private bool _testing, _applying, _sampleRun;
    private ChunkerTestResult? _primary, _secondary;

    private ChunkerManagementState? Management => Workbench.Snapshot?.Chunking;
    private string? PrimaryId => Management?.Chunkers.Any(c => c.ChunkerId == SelectedChunker) == true ? SelectedChunker
        : Management?.Chunkers.FirstOrDefault(c => c.ChunkerId == "markdown-production")?.ChunkerId ?? Management?.Chunkers.FirstOrDefault()?.ChunkerId;
    private bool Compare => CompareMode != "0";
    private int? FocusIndex => FocusedChunk ?? _primary?.Chunks.FirstOrDefault()?.Index;
    private bool TestDrift => _primary is { } result
        && (result.ChunkerId != PrimaryId || result.DocumentName != EffectiveDocumentName || result.OriginalText != _source);
    private string EffectiveDocumentName => string.IsNullOrWhiteSpace(_documentName) ? "sample.md" : _documentName.Trim();

    protected override async Task OnParametersSetAsync()
    {
        await LoadPreviewsAsync();
        await InitializeExampleAsync();
    }

    private async Task RefreshChunkingAsync()
    {
        await RefreshAsync();
        _loadedDrafts = null;
        await LoadPreviewsAsync();
        await InitializeExampleAsync();
    }

    private async Task InitializeExampleAsync()
    {
        if (_sampleRun || PrimaryId is null || IsRetired) return;
        _sampleRun = true;
        await LoadSampleAsync("rag", preserveFocus: true);
    }

    private Dictionary<string, string> Drafts()
    {
        var pairs = (RoutingDrafts ?? []).Select(input => input.Split("::", 2, StringSplitOptions.None));
        var drafts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in pairs)
            if (pair.Length == 2 && Management?.Routes.Any(r => r.Extension == pair[0] && r.CandidateChunkerIds.Contains(pair[1])) == true)
                drafts[pair[0]] = pair[1];
        return drafts;
    }

    private string TargetFor(ChunkerRouteDescriptor route) => Drafts().GetValueOrDefault(route.Extension, route.DefaultChunkerId);
    private void SetRouteTarget(ChunkerRouteDescriptor route, string target)
    {
        var drafts = Drafts();
        if (route.DefaultChunkerId == target) drafts.Remove(route.Extension); else drafts[route.Extension] = target;
        SetQuery(new Dictionary<string, object?>
        {
            ["route"] = drafts.Count == 0 ? null : drafts.Select(pair => $"{pair.Key}::{pair.Value}").ToArray()
        });
    }

    private Task LoadPreviewsAsync() => RunAsync(async token =>
    {
        var current = RoutingDrafts ?? [];
        if (_loadedDrafts?.SequenceEqual(current) == true) return;
        _loadedDrafts = current;
        var generation = ++_previewGeneration;
        _previews.Clear();
        var pending = Drafts().Select(async pair => (pair.Key, Result: await Chunkers.PreviewRoutingChangeAsync(pair.Key, pair.Value)));
        var previews = await Task.WhenAll(pending);
        token.ThrowIfCancellationRequested();
        if (generation != _previewGeneration) return;
        foreach (var preview in previews) _previews[preview.Key] = preview.Result;
    });

    private Task ApplyRouteAsync(ChunkerRouteDescriptor route, string target) => RunAsync(async token =>
    {
        if (_applying || Management is not { } management
            || _previews.GetValueOrDefault(route.Extension)?.Data is not { } shown || shown.TargetChunkerId != target) return;
        _applying = true;
        try
        {
            var fresh = await Chunkers.PreviewRoutingChangeAsync(route.Extension, target);
            token.ThrowIfCancellationRequested();
            _previews[route.Extension] = fresh;
            if (fresh.IsFailure() || fresh.Data is not { } plan) { Report(fresh.WithoutData()); return; }
            if (shown.EditRevision != plan.EditRevision)
            {
                Report(Result.Failure(K("chkRouteConflict")));
                return;
            }
            if (plan.AffectedDocumentCount > 0 && !await ConfirmAsync(K("confirmRouteTitle"),
                    K("confirmRouteBody", plan.Extension, ChunkerName(management, target), plan.AffectedDocumentCount), K("chkApply"))) return;
            token.ThrowIfCancellationRequested();
            var result = await Chunkers.ApplyRoutingChangeAsync(plan, token);
            if (result.Data?.RequiresReview == true) Warn(K("chkRouteReview"));
            else Report(result.WithoutData());
            if (!result.IsSuccess()) return;
            SetRouteTarget(route, route.DefaultChunkerId);
            await Workbench.RefreshAsync(force: true, sample: true, token);
        }
        finally { _applying = false; }
    });

    private void ToggleCompare(ChangeEventArgs args) => SetQuery("compare", (bool)args.Value! ? null : "0");
    private void SetPrimary(string id) => SetQuery("primary", id == "markdown-production" ? null : id);
    private void SetFocus(int index) => SetQuery("focus", index.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private Task LoadSampleAsync(string key, bool preserveFocus = false)
    {
        _documentName = key switch { "rag" => "rag-architecture.md", "approach" => "approach-holding-sop.md", _ => "sample.md" };
        _source = key == "minimal" ? K("sample.minimal.text") :
            string.Join("\n\n", Enumerable.Range(1, 7).Select(index =>
                index is 1 or 6 ? K($"sample.{key}.heading{index}") + "\n\n" + K($"sample.{key}.paragraph{index}") : K($"sample.{key}.paragraph{index}")));
        return AnalyzeAsync(preserveFocus);
    }

    private Task AnalyzeAsync() => AnalyzeAsync(preserveFocus: false);

    private Task AnalyzeAsync(bool preserveFocus) => RunAsync(async token =>
    {
        if (_testing || PrimaryId is not { } id || Management is not { } management || string.IsNullOrWhiteSpace(_source)) return;
        var alternate = management.Chunkers.FirstOrDefault(c => c.ChunkerId != id);
        var name = EffectiveDocumentName;
        var text = _source;
        _testing = true;
        _testError = null;
        try
        {
            var first = Chunkers.TestChunkerAsync(id, name, text);
            var second = alternate is null ? null : Chunkers.TestChunkerAsync(alternate.ChunkerId, name, text);
            if (second is not null) await Task.WhenAll(first, second); else await first;
            token.ThrowIfCancellationRequested();
            var primary = await first;
            if (primary.IsFailure() || primary.Data is null) { _testError = primary.Message ?? K("chunkingTestFailed"); return; }
            _primary = primary.Data;
            if (second is not null)
            {
                var comparison = await second;
                _secondary = comparison.Data;
                if (comparison.IsFailure()) _testError = comparison.Message ?? K("chunkingTestFailed");
            }
            else _secondary = null;
            if (!preserveFocus) SetQuery("focus", null);
        }
        finally { _testing = false; }
    });

    private string ChunkerName(ChunkerManagementState management, string id) =>
        management.Chunkers.FirstOrDefault(c => c.ChunkerId == id) is { } chunker ? ChunkerTitle(chunker) : id;
    private string ChunkerTitle(ChunkerDescriptor chunker) => chunker.ChunkerId switch
    {
        "markdown-production" => K("productionChunker"),
        "markdown-simple" => K("simpleChunker"),
        _ => chunker.DisplayName
    };
    private string ChunkerDescription(ChunkerDescriptor chunker) => chunker.ChunkerId switch
    {
        "markdown-production" => K("productionChunkerDescription"),
        "markdown-simple" => K("simpleChunkerDescription"),
        _ => chunker.Description ?? "—"
    };
    private string PolicyLabel(ChunkerWindowPolicy? policy)
    {
        if (policy is null) return "—";
        var values = new List<string>();
        if (policy.TargetCharacters is { } target) values.Add(K("policyTarget", target));
        values.Add(K("policyMaximum", policy.MaximumCharacters));
        if (policy.MinimumCharacters is { } minimum) values.Add(K("policyMinimum", minimum));
        values.Add(K("policyOverlap", policy.OverlapCharacters));
        if (policy.FirstHeadingLevel is { } first && policy.LastHeadingLevel is { } last) values.Add($"H{first}–H{last}");
        return string.Join(" · ", values);
    }
}
