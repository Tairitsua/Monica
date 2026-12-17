using Microsoft.AspNetCore.Components;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.RAG.Facades;
using Monica.Core.Results;

namespace Monica.AI.UI.Shared.Support;

/// <summary>Owns route-held queue filters and admits collection-scoped batch and reindex commands.</summary>
public abstract class KnowledgeQueuePageBase : KnowledgeRetrievalPageBase
{
    [Inject] private RAGIndexingFacade Indexing { get; set; } = null!;
    [Inject] private RAGVectorStoreFacade Vectors { get; set; } = null!;

    /// <summary>Search term applied to visible queue records.</summary>
    [SupplyParameterFromQuery(Name = "q")] public string? QueueFilter { get; set; }
    /// <summary>Persisted queue status filter.</summary>
    [SupplyParameterFromQuery(Name = "status")] public string? QueueStatus { get; set; }
    /// <summary>Explicitly selected document keys, including selections outside the current filter.</summary>
    [SupplyParameterFromQuery(Name = "selected")] public string[]? SelectedDocuments { get; set; }

    // Send one same-page replacement at a time. Later edits compose on the requested URL.
    private protected bool QueueNavigationStarted { get; private set; }
    private protected (string From, string To)? QueueChange { get; private set; }
    private string? _target;
    private string[]? _selection;
    private protected string[]? QueueSelection => _selection ?? SelectedDocuments;

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        if (QueueChange is not { } change || Nav.Uri == change.From) return;
        if (Nav.Uri == change.To && _target is { } target && target != change.To)
        {
            QueueChange = (Nav.Uri, target);
            return;
        }

        // Anything except an intermediate acknowledgement supersedes the pending edits.
        QueueChange = null;
        _target = null;
        _selection = null;
    }

    private protected void SetQueueQuery(string key, object? value) =>
        SetQueueQuery(new Dictionary<string, object?> { [key] = value });

    private protected void SetQueueQuery(IReadOnlyDictionary<string, object?> changes)
    {
        var from = _target ?? Nav.Uri;
        var to = Nav.GetUriWithQueryParameters(from, changes);
        if (from == to) return;
        QueueNavigationStarted = true;
        _target = to;
        QueueChange ??= (Nav.Uri, to);
    }

    private bool _admitting;
    private protected bool IsAdmitting => _admitting;
    private protected int Concurrency { get; set; } = 5;
    private protected override bool PollQueue => true;
    private protected RAGIndexingFacade IndexingFacade => Indexing;
    private protected RAGVectorStoreFacade VectorFacade => Vectors;

    private protected void SetSelected(string[] selection)
    {
        SetQueueQuery("selected", selection.Length > 0 ? selection : null);
        if (QueueChange is not null) _selection = selection;
    }

    private protected Task StartOneAsync(DocumentQueueItem document) => StartBatchesAsync([document]);

    private protected Task StartBatchesAsync(IReadOnlyList<DocumentQueueItem> documents) => RunAsync(async token =>
    {
        if (_admitting || documents.Count == 0) return;
        var concurrency = Concurrency;
        _admitting = true;
        try
        {
            var admitted = new List<(string Id, string[] Documents)>();
            foreach (var group in documents.GroupBy(d => d.KnowledgeBaseId, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (Workbench.Snapshot?.Find(group.Key) is not { IsProviderValid: true } collection
                    || Workbench.IsBatchActive(collection)) continue;
                if (!await EnsureReusableAsync(collection, token)) return;
                admitted.Add((group.Key, group.Select(document => document.Id).ToArray()));
            }

            token.ThrowIfCancellationRequested();
            foreach (var batch in admitted) Workbench.SubmitBatch(batch.Id, batch.Documents, concurrency);
            if (admitted.Count == 0) return;
            NeedsBatchObservation = true;
            SetSelected([]);
            await Workbench.RefreshAsync(force: true, sample: false, token);
        }
        finally { _admitting = false; }
    });

    private protected Task CancelBatchAsync(string id) => RunAsync(async token =>
    {
        var result = await Indexing.CancelBatchAsync(id, token);
        token.ThrowIfCancellationRequested();
        Report(result);
        NeedsBatchObservation = true;
        await Workbench.RefreshAsync(force: true, sample: false, token);
    });

    private protected Task ReindexAsync(DocumentQueueItem document) => RunAsync(async token =>
    {
        if (!await ConfirmAsync(K("reindexTitle"), K("reindexDocumentBody", document.Name), K("actReindex"))) return;
        token.ThrowIfCancellationRequested();
        Report(await Indexing.QueueDocumentForReindexAsync(document.KnowledgeBaseId, document.Id));
        await Workbench.RefreshAsync(force: true, sample: true, token);
    });

    private protected async Task<bool> EnsureReusableAsync(KnowledgeCollectionView collection, CancellationToken token)
    {
        if (collection.Chunks > 0 || collection.Done > 0) return true;
        var result = await Vectors.GetCollectionStatusAsync(collection.Id);
        token.ThrowIfCancellationRequested();
        if (result.IsFailure() || result.Data is not { } status)
        {
            Report(result.WithoutData());
            return false;
        }
        if (!status.WasChecked)
        {
            Report(Result.Failure(status.ErrorMessage ?? K("vectorsDownShort")));
            return false;
        }
        if (!status.Exists) return true;
        if (!await ConfirmAsync(K("confirmOverwriteTitle"), K("confirmOverwriteBody", status.CollectionName),
                K("overwriteAction"))) return false;
        token.ThrowIfCancellationRequested();
        var overwrite = await Vectors.OverwriteCollectionAsync(collection.Id);
        Report(overwrite.WithoutData());
        return overwrite.IsSuccess();
    }
}
