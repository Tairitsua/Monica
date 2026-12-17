using Microsoft.AspNetCore.Components;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.UI.Shared.Support;
using Monica.UI.Shared.Components.Visual;
using static Monica.AI.UI.Shared.Support.KnowledgeRetrievalRoutes;

namespace Monica.AI.UI.Pages;

public partial class RAGManagePage
{
    public const string PAGE_URL = QUEUE;

    /// <summary>Optional collection filter for the host-wide queue.</summary>
    [SupplyParameterFromQuery(Name = "kb")] public string? KbFilter { get; set; }

    private bool _probing;
    private MoVisualRole StoreRole =>
        Workbench.Snapshot?.Collections.Any(kb => kb.Evidence.VectorStoreUnavailable) == true || Workbench.VectorProbe is { Succeeded: false }
            ? MoVisualRole.Error
            : Workbench.VectorProbe is { Succeeded: true } || Workbench.Snapshot?.Collections.Any(kb => kb.VectorState is "Present" or "Missing") == true
                ? MoVisualRole.Success : MoVisualRole.Neutral;
    private string StoreStatus => StoreRole == MoVisualRole.Error ? K("vsStatusFail") :
        Workbench.VectorProbe is { } probe ? K("vsStatusOk", Math.Round(probe.Duration.TotalMilliseconds)) : K("vsStatusIdle");

    private Task ProbeStoreAsync() => RunAsync(async token =>
    {
        if (_probing) return;
        _probing = true;
        try { await Workbench.ProbeVectorAsync(token); }
        finally { _probing = false; }
    });

    private IReadOnlyList<DocumentQueueItem> Queue(IEnumerable<KnowledgeCollectionView> collections) =>
        collections.Where(kb => string.IsNullOrEmpty(KbFilter) || KbFilter == "all" || kb.Id.Equals(KbFilter, StringComparison.OrdinalIgnoreCase))
            .SelectMany(kb => kb.Documents).OrderBy(document => document.Status switch
            {
                DocumentStatus.Indexing => 0, DocumentStatus.Error => 1, DocumentStatus.Pending => 2, _ => 3
            }).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    private void ClearFilters() =>
        SetQueueQuery(new Dictionary<string, object?> { ["kb"] = null, ["q"] = null, ["status"] = null });

    private string Dimensions(int? value) => value is { } dimensions ? $"{dimensions}d" : K("unknownDimensions");
}
