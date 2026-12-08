using System.Globalization;
using Microsoft.AspNetCore.Components;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.RAG.Facades;
using Monica.AI.RAG.Models;
using Monica.AI.UI.Shared.Support;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Visual;
using static Monica.AI.UI.Shared.Support.KnowledgeRetrievalRoutes;

namespace Monica.AI.UI.Pages;

public partial class RAGDebugPage
{
    public const string PAGE_URL = LAB;

    [Inject] private RAGSearchFacade Search { get; set; } = null!;
    [Inject] private EmbeddingModelFacade Embeddings { get; set; } = null!;

    /// <summary>Selected knowledge bases, encoded as comma-separated business IDs.</summary>
    [SupplyParameterFromQuery(Name = "kbs")] public string? ScopeIds { get; set; }
    /// <summary>Filter for the preflight collection matrix.</summary>
    [SupplyParameterFromQuery(Name = "scopeq")] public string? ScopeFilter { get; set; }
    /// <summary>Requested result limit.</summary>
    [SupplyParameterFromQuery(Name = "top")] public int? TopK { get; set; }
    /// <summary>Optional provider and model used only for query embeddings.</summary>
    [SupplyParameterFromQuery(Name = "model")] public string? ModelKey { get; set; }

    private static readonly int[] TopKChoices = [3, 5, 10, 15, 20];
    private static readonly string[] SampleQueries = ["sampleQueryProcedures", "sampleQueryVectors", "sampleQueryRecovery"];
    private IReadOnlyList<TextSearchResult> _results = [];
    private string _query = "";
    private SearchRequest? _submitted;
    private string? _searchError;
    private bool _searching;
    private int _activeRank;
    private int EffectiveTopK => TopK is { } requested && TopKChoices.Contains(requested) ? requested : 5;
    private EmbeddingModelDiagnosticInfo? Override => Workbench.Snapshot?.Models
        .FirstOrDefault(m => m.IsProviderValid && string.Equals(m.ModelKey, ModelKey, StringComparison.OrdinalIgnoreCase));
    private HashSet<string> SelectedIds => (ScopeIds switch
    {
        null => Workbench.Snapshot?.Collections.Select(kb => kb.Id) ?? [],
        "" or "~" => [],
        _ => ScopeIds.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
    }).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private bool Drift => _submitted is { } request && (request.TopK != EffectiveTopK
        || request.Query != _query.Trim() || request.ModelKey != (ModelKey ?? "") || !SelectedIds.SetEquals(request.Ids));

    private void SetTopK(int value) => SetQuery("top", value == 5 ? null : value.ToString(CultureInfo.InvariantCulture));
    private void SetModel(string value) => SetQuery("model", string.IsNullOrEmpty(value) ? null : value);
    private void FilterScope(ChangeEventArgs args) => SetQuery("scopeq", string.IsNullOrEmpty((string?)args.Value) ? null : (string?)args.Value);
    private void SelectScope(IEnumerable<string> ids)
    {
        var joined = string.Join(',', ids.Order(StringComparer.OrdinalIgnoreCase));
        SetQuery("kbs", joined.Length == 0 ? "~" : joined);
    }

    private void SelectAll() => SetQuery("kbs", null);
    private void ToggleScope(string id)
    {
        var selected = SelectedIds;
        if (!selected.Add(id)) selected.Remove(id);
        SelectScope(selected);
    }

    private ScopeEntry[] GetScope(KnowledgeRetrievalSnapshot snapshot)
    {
        var selected = SelectedIds;
        var model = Override;
        return snapshot.Collections.Select(kb => new ScopeEntry(kb, selected.Contains(kb.Id), Classify(kb, model))).ToArray();
    }

    private Eligibility Classify(KnowledgeCollectionView kb, EmbeddingModelDiagnosticInfo? model)
    {
        if (!kb.IsBound) return Eligibility.LookupOnly;
        if (!kb.IsProviderValid) return Eligibility.InvalidProvider;
        if (!kb.Documents.Any(d => d.Status == DocumentStatus.Done && d.ChunkCount > 0)) return Eligibility.Unindexed;
        if (model is not null && Dimensions(model) is { } requested && Dimensions(kb.Model) is { } existing && requested != existing)
            return Eligibility.DimensionConflict;
        if (kb.VectorState is "StoreError" or "Missing" or "Unavailable") return Eligibility.VectorsMissing;
        return model is not null && !model.ModelKey.Equals(kb.BindingKey, StringComparison.OrdinalIgnoreCase)
            ? Eligibility.ModelDiffers : Eligibility.Searchable;
    }

    private int? Dimensions(EmbeddingModelDiagnosticInfo? model) => model?.Dimensions is > 0 ? model.Dimensions
        : model is not null && Workbench.ModelProbes.TryGetValue(model.ModelKey, out var probe) && probe.Succeeded
            ? probe.Dimensions : null;

    private Task RunSampleAsync(string key)
    {
        _query = K(key);
        return SearchAsync();
    }

    private Task SearchAsync() => RunAsync(async token =>
    {
        if (_searching || string.IsNullOrWhiteSpace(_query) || Workbench.Snapshot is not { } snapshot) return;
        var selected = GetScope(snapshot).Where(s => s.Selected).ToArray();
        if (selected.Length == 0 || selected.Any(scope => scope.State == Eligibility.DimensionConflict)) return;

        var choice = Override;
        if (!string.IsNullOrEmpty(ModelKey) && choice is null) return;
        var request = new SearchRequest(_query.Trim(), selected.Select(s => s.Collection.Id).ToArray(),
            selected.Select(s => s.Collection.Collection.Name).ToArray(), EffectiveTopK, choice?.ModelKey ?? "",
            choice?.ModelName ?? K("retUseOwnModel"), selected.Count(s => s.Skipped),
            selected.Count(s => s.State == Eligibility.VectorsMissing));
        _searching = true;
        _searchError = null;
        try
        {
            if (choice is not null)
            {
                var models = selected.Where(s => !s.Skipped).Select(s => s.Collection.Model!).Append(choice)
                    .DistinctBy(model => model.ModelKey, StringComparer.OrdinalIgnoreCase).Where(model => Dimensions(model) is null);
                foreach (var model in models)
                {
                    var test = await Embeddings.TestEmbeddingModelConnectionAsync(model.ProviderId, model.ModelName, token);
                    token.ThrowIfCancellationRequested();
                    if (test.Data is not { Succeeded: true, Dimensions: > 0 } probe)
                    {
                        _searchError = test.Data?.Message ?? test.Message ?? K("unknownDimensions");
                        return;
                    }
                    Workbench.ModelProbes[model.ModelKey] = probe;
                }
                if (selected.Any(s => Classify(s.Collection, choice) == Eligibility.DimensionConflict)) return;
            }

            _submitted = request;
            _activeRank = 0;
            _results = [];
            var queryOverride = choice is null ? null : new RAGSearchEmbeddingOverride(choice.ProviderId, choice.ModelName);
            var response = await Search.SearchAsync(request.Query, request.Ids, request.TopK, queryOverride, token);
            token.ThrowIfCancellationRequested();
            if (response.IsSuccess() && response.Data is { } results) _results = results;
            else _searchError = response.Message ?? K("searchFailed");
        }
        finally { _searching = false; }
    });

    private static bool HasEvidence(TextSearchResult hit) => !string.IsNullOrEmpty(hit.KnowledgeBaseId) && !string.IsNullOrEmpty(hit.DocumentId);
    private void InspectHit(TextSearchResult hit)
    {
        if (HasEvidence(hit)) OpenEvidence(Inspect("chunks", hit.KnowledgeBaseId!, hit.DocumentId), hit.ChunkIndex);
    }

    private static string RawScore(double? value) => value?.ToString("G17", CultureInfo.InvariantCulture) ?? "—";
    private static string FormatScore(double? value) => value?.ToString("0.0000", CultureInfo.InvariantCulture) ?? "—";
    private static string Percent(double value) => (Math.Clamp(value, 0, 1) * 100).ToString("0.###", CultureInfo.InvariantCulture) + "%";
    private string ScoreWidth(TextSearchResult hit)
    {
        if (hit.Score is not { } score) return "0%";
        if (hit.ScoreKind == TextSearchScoreKind.VectorSimilarity) return Percent(score);
        var strongest = _results.Where(r => r.ScoreKind == TextSearchScoreKind.HybridRank).Max(r => r.Score) ?? 0;
        return Percent(strongest > 0 ? score / strongest : 0);
    }

    private static MoVisualRole ScoreRole(TextSearchResult hit) => hit.ScoreKind == TextSearchScoreKind.HybridRank ? MoVisualRole.Third : MoVisualRole.Info;
    private string ScoreLabel(TextSearchResult hit) => K(hit.ScoreKind == TextSearchScoreKind.HybridRank ? "scoreHybrid" : "scoreSimilarity");

    private static MoVisualRole ScopeRole(Eligibility value) => value switch
    {
        Eligibility.Searchable => MoVisualRole.Success,
        Eligibility.VectorsMissing or Eligibility.ModelDiffers => MoVisualRole.Warning,
        Eligibility.InvalidProvider or Eligibility.DimensionConflict => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    private enum Eligibility { Searchable, VectorsMissing, InvalidProvider, DimensionConflict, ModelDiffers, LookupOnly, Unindexed }

    private sealed record ScopeEntry(KnowledgeCollectionView Collection, bool Selected, Eligibility State)
    {
        internal bool CanSearch => State is Eligibility.Searchable or Eligibility.ModelDiffers;
        internal bool Skipped => State is Eligibility.LookupOnly or Eligibility.InvalidProvider or Eligibility.Unindexed;
    }

    private sealed record SearchRequest(string Query, string[] Ids, string[] Names,
        int TopK, string ModelKey, string ModelLabel, int Skipped, int Missing);
}
