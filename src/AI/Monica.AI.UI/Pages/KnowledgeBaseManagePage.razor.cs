using Microsoft.AspNetCore.Components;
using Monica.AI.KnowledgeBase.Facades;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.RAG.Facades;
using Monica.AI.RAG.Models;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.UIKnowledgeBase.Components;
using Monica.Core.Results;
using Monica.Markdown.Models;
using MudBlazor;
using static Monica.AI.UI.Shared.Support.KnowledgeRetrievalRoutes;

namespace Monica.AI.UI.Pages;

public partial class KnowledgeBaseManagePage
{
    public const string PAGE_URL = CORPUS;
    private static readonly DocumentStatus[] DocumentLegend =
        [DocumentStatus.Done, DocumentStatus.Indexing, DocumentStatus.Pending, DocumentStatus.Error];
    private static readonly string[] StandingChoices = ["all", "attention", "indexing", "ready", "lookup"];
    private static readonly string[] CorpusColumns = ["colKb", "colBinding", "colDocs", "colChunks", "colVector", "colActions"];

    [Inject] private KnowledgeBaseFacade Bases { get; set; } = null!;
    [Inject] private KnowledgeDocumentFacade Documents { get; set; } = null!;
    [Inject] private EmbeddingModelFacade Embeddings { get; set; } = null!;

    /// <summary>Immutable business ID of the collection shown in the nested workspace.</summary>
    [Parameter] public string? KnowledgeBaseId { get; set; }

    /// <summary>Standing filter on the corpus inventory.</summary>
    [SupplyParameterFromQuery(Name = "standing")] public string? Standing { get; set; }

    /// <summary>Originating workbench URL for a nested collection visit.</summary>
    [SupplyParameterFromQuery(Name = "return")] public string? ReturnRoute { get; set; }

    private string? _openedCollection, _lane, _draftModel, _sourceError;
    private bool _catalogLoaded, _mutating;
    private IReadOnlyList<MarkdownDocumentGroup> _markdownGroups = [];
    private string? _markdownGroup;

    private KnowledgeCollectionView? Selected => Workbench.Snapshot?.Find(KnowledgeBaseId);
    private string PageHeading => KnowledgeBaseId is null ? K("titles.0")
        : Selected?.Collection.Name ?? (Workbench.Snapshot is null ? K("collectionBreadcrumb") : K("colNotFoundTitle"));

    protected override Task OnParametersSetAsync()
    {
        if (!string.Equals(_openedCollection, KnowledgeBaseId, StringComparison.OrdinalIgnoreCase))
        {
            _openedCollection = KnowledgeBaseId;
            _draftModel = null;
        }
        return KnowledgeBaseId is not null && !_catalogLoaded ? LoadMarkdownGroupsAsync() : Task.CompletedTask;
    }

    private Task LoadMarkdownGroupsAsync() => RunAsync(async token =>
    {
        _catalogLoaded = true;
        var result = await Documents.GetMarkdownGroupsAsync();
        token.ThrowIfCancellationRequested();
        _sourceError = result.IsFailure() ? result.Message ?? K("markdownUnavailable") : null;
        _markdownGroups = result.Data?.Where(group => group.IsValid).ToArray() ?? [];
        _markdownGroup ??= _markdownGroups.FirstOrDefault()?.Key;
    });

    private async Task RefreshCollectionAsync()
    {
        await RefreshAsync();
        if (KnowledgeBaseId is not null && !IsRetired) await LoadMarkdownGroupsAsync();
    }

    private string CorpusLink(KnowledgeCollectionView collection) =>
        Collection(collection.Id, new Uri(Nav.GetUriWithQueryParameters(new Dictionary<string, object?>
        { ["inspect"] = null, ["chunk"] = null, ["raw"] = null })).PathAndQuery);

    private static string? Clean(string? query) => string.IsNullOrEmpty(query) ? null : query;

    private void ClearFilters() =>
        SetQuery(new Dictionary<string, object?> { ["q"] = null, ["status"] = null, ["standing"] = null });

    private string VectorLabel(KnowledgeCollectionView kb) => !kb.IsBound ? K("lookupOnlyTag")
        : kb.VectorState == "Missing" ? K("missingKeysBadge", kb.Evidence.Validation!.MissingVectorRecordKeys.Count)
        : K($"vectorState.{kb.VectorState}");

    private string VectorSummary(KnowledgeCollectionView kb) => kb.VectorState switch
    {
        "Present" => K("vectorsVerifiedSample", kb.Evidence.Validation!.IndexedDocumentCount, kb.Evidence.Validation.IndexedChunkCount),
        "Missing" => K("missingKeysBadge", kb.Evidence.Validation!.MissingVectorRecordKeys.Count),
        "StoreError" => K("vectorsDownShort"),
        "Unavailable" => K("validationUnavailableFinding"),
        _ => K("vectorsNoMeta")
    };

    private string CollectionFinding(KnowledgeCollectionView kb) => !kb.IsBound ? K("bindingLookupHint") : kb.VectorState switch
    {
        "Present" => K("vectorPresentDetail", kb.Evidence.Validation!.IndexedDocumentCount, kb.Evidence.Validation.IndexedChunkCount),
        "Missing" => K("vectorMissingDetail", kb.Evidence.Validation!.MissingDocumentPath ?? "—",
            kb.Evidence.Validation.MissingVectorRecordKeys.Count),
        "StoreError" => K("vectorStoreUnavailable"),
        "Unavailable" => kb.Evidence.ValidationError ?? K("vectorUnavailableDetail"),
        _ => K("vectorNoIndexDetail")
    };

    private static string ModelLabel(EmbeddingModelDiagnosticInfo model) =>
        model.Dimensions is { } dimensions ? $"{model.ModelName} · {model.ProviderDisplayName} · {dimensions}d"
            : $"{model.ModelName} · {model.ProviderDisplayName}";

    private Task EditAsync(KnowledgeCollectionView? collection) => MutateAsync(async token =>
    {
        var parameters = new DialogParameters
        {
            [nameof(CreateKnowledgeBaseDialog.InitialId)] = collection?.Id,
            [nameof(CreateKnowledgeBaseDialog.InitialName)] = collection?.Collection.Name,
            [nameof(CreateKnowledgeBaseDialog.InitialDescription)] = collection?.Collection.Description,
            [nameof(CreateKnowledgeBaseDialog.ExistingIds)] = Workbench.Snapshot?.Collections.Select(item => item.Id).ToArray(),
            [nameof(CreateKnowledgeBaseDialog.IsIdReadOnly)] = collection is not null,
            [nameof(CreateKnowledgeBaseDialog.SubmitText)] = K(collection is null ? "dlgCreate" : "dlgSave")
        };
        var edit = await DialogSession.ShowAsync<CreateKnowledgeBaseDialog>(
            K(collection is null ? "dlgCreateTitle" : "dlgEditTitle"), parameters, SmallDialog);
        token.ThrowIfCancellationRequested();
        if (edit is not { Canceled: false, Data: KnowledgeBaseDialogResult data }) return;
        var result = collection is null ? await Bases.CreateAsync(data.Id, data.Name, data.Description)
            : await Bases.UpdateAsync(collection.Id, data.Name, data.Description);
        token.ThrowIfCancellationRequested();
        Report(result.WithoutData());
        if (!result.IsSuccess()) return;
        await Workbench.RefreshAsync(force: true, sample: true, token);
        if (collection is null && !IsRetired) Nav.NavigateTo(Collection(data.Id, CORPUS));
    });

    private Task DeleteAsync(KnowledgeCollectionView kb) => MutateAsync(async token =>
    {
        if (!await ConfirmAsync(K("confirmDeleteKbTitle"), K("confirmDeleteKbBody", kb.Collection.Name), K("del"))) return;
        token.ThrowIfCancellationRequested();
        var result = await Bases.DeleteAsync(kb.Id);
        Report(result);
        if (result.IsFailure()) return;
        await Workbench.RefreshAsync(force: true, sample: true, token);
        if (!IsRetired && KnowledgeBaseId == kb.Id) Nav.NavigateTo(SafeReturn(ReturnRoute));
    });

    private Task ChangeBindingAsync(KnowledgeCollectionView kb, string key) => MutateAsync(async token =>
    {
        if (Workbench.IsBatchActive(kb) || !EmbeddingModelOption.TryParseModelKey(key, out var provider, out var model)) return;
        if (kb.Done > 0 || kb.Chunks > 0)
        {
            if (!await ConfirmAsync(K("confirmSwitchModelTitle"), K("confirmSwitchModelBody", kb.Collection.Name, model), K("bindingSwitch"))) return;
        }
        else if (!await EnsureReusableAsync(kb, token)) return;
        token.ThrowIfCancellationRequested();
        var result = await Embeddings.SetKnowledgeBaseEmbeddingModelAsync(kb.Id, provider, model);
        Report(result);
        if (result.IsSuccess()) _draftModel = null;
        await Workbench.RefreshAsync(force: true, sample: true, token);
    });

    private Task RemoveSupportAsync(KnowledgeCollectionView kb) => MutateAsync(async token =>
    {
        if (Workbench.IsBatchActive(kb)
            || !await ConfirmAsync(K("confirmRemoveRagTitle"), K("confirmRemoveRagBody", kb.Collection.Name), K("bindingRemove"))) return;
        token.ThrowIfCancellationRequested();
        var result = await VectorFacade.RemoveSupportAsync(kb.Id);
        token.ThrowIfCancellationRequested();
        if (result.IsFailure() && result.Metadata is IDictionary<string, object?> metadata
            && metadata.TryGetValue(RAGVectorStoreFacade.CAN_FORCE_REMOVE_RAG_SUPPORT_METADATA_KEY, out var value) && value is true)
        {
            var collectionName = Workbench.Snapshot?.Store?.CollectionNamePrefix + kb.Id;
            if (!await ConfirmAsync(K("confirmForceRemoveTitle"), K("confirmForceRemoveBody", collectionName), K("confirmForceRemoveBtn"))) return;
            token.ThrowIfCancellationRequested();
            result = await VectorFacade.RemoveSupportAsync(kb.Id, forceLocalMetadataRemoval: true);
        }
        Report(result.WithoutData());
        if (result.Data?.StaleVectorCollectionMayRemain == true) Warn(K("staleCollectionAfterRemoval"));
        if (result.IsSuccess()) _draftModel = null;
        await Workbench.RefreshAsync(force: true, sample: true, token);
    });

    private Task QueueAllAsync(KnowledgeCollectionView kb) => MutateAsync(async token =>
    {
        if (!await ConfirmAsync(K("reindexTitle"), K("reindexAllBody", kb.Collection.Name), K("vectorQueueAllReindex"))) return;
        token.ThrowIfCancellationRequested();
        Report((await IndexingFacade.QueueKnowledgeBaseForReindexAsync(kb.Id)).WithoutData());
        await Workbench.RefreshAsync(force: true, sample: true, token);
    });

    private Task ClearDocumentsAsync(KnowledgeCollectionView kb, bool all) => MutateAsync(async token =>
    {
        if (!await ConfirmAsync(K(all ? "confirmClearAllTitle" : "confirmClearPendingTitle"),
                K(all ? "confirmClearAllBody" : "confirmClearPendingBody", kb.Collection.Name,
                    all ? kb.Documents.Count : kb.Pending + kb.Errors), K(all ? "clearAllDocs" : "removeUnfinished"))) return;
        token.ThrowIfCancellationRequested();
        var result = all ? await Documents.ClearDocumentsAsync(kb.Id) : await IndexingFacade.ClearPendingQueueAsync(kb.Id);
        Report(result.WithoutData());
        await Workbench.RefreshAsync(force: true, sample: true, token);
    });

    private Task DeleteDocumentAsync(DocumentQueueItem document) => MutateAsync(async token =>
    {
        if (!await ConfirmAsync(K("confirmDeleteDocTitle"), K("confirmDeleteDocBody", document.Name), K("actDeleteDoc"))) return;
        token.ThrowIfCancellationRequested();
        Report(await Documents.RemoveDocumentAsync(document.KnowledgeBaseId, document.Id));
        await Workbench.RefreshAsync(force: true, sample: true, token);
    });

    private Task ImportAsync(KnowledgeCollectionView kb) => MutateAsync(async token =>
    {
        if (_markdownGroup is not { } group) return;
        var available = await Documents.GetMarkdownDocumentsAsync(group);
        token.ThrowIfCancellationRequested();
        if (available.IsFailure() || available.Data is not { } source) { Report(available.WithoutData()); return; }
        var parameters = new DialogParameters
        {
            [nameof(DocumentSelectionDialog.AvailableDocuments)] = source.ToList(),
            [nameof(DocumentSelectionDialog.ExistingDocumentIds)] = kb.Documents.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)
        };
        var dialog = await DialogSession.ShowAsync<DocumentSelectionDialog>(K("dlgImportTitle"), parameters,
            SmallDialog with { MaxWidth = MaxWidth.Medium });
        token.ThrowIfCancellationRequested();
        if (dialog is not { Canceled: false, Data: List<string> ids }) return;
        Report((await Documents.ImportMarkdownDocumentsAsync(kb.Id, group, ids)).WithoutData());
        await Workbench.RefreshAsync(force: true, sample: true, token);
    });

    private Task UploadAsync(KnowledgeCollectionView kb) => MutateAsync(async token =>
    {
        var dialog = await DialogSession.ShowAsync<KnowledgeSourceUploadDialog>(K("dlgUploadTitle"), new(),
            SmallDialog with { MaxWidth = MaxWidth.Medium });
        token.ThrowIfCancellationRequested();
        if (dialog is not { Canceled: false, Data: KnowledgeSourceUpload data }) return;
        Report(await Documents.UploadDocumentAsync(kb.Id, data.FileName, data.Content));
        await Workbench.RefreshAsync(force: true, sample: true, token);
    });

    private Task MutateAsync(Func<CancellationToken, Task> action) => RunAsync(async token =>
    {
        if (_mutating) return;
        _mutating = true;
        try { await action(token); }
        finally { _mutating = false; }
    });

    private static readonly DialogOptions SmallDialog = new()
    { MaxWidth = MaxWidth.Small, FullWidth = true, CloseOnEscapeKey = true, BackgroundClass = "mo-side-sheet-backdrop" };
}
