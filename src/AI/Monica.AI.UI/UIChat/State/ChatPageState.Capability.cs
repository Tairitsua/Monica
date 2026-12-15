using Monica.Core.Results;

namespace Monica.AI.UI.UIChat.State;

public sealed partial class ChatPageState
{
    internal async Task RefreshCapabilityCandidatesAsync()
    {
        if (_disposed) return;
        await _operations.RunAsync(_ => LoadCapabilityCandidatesAsync());
        if (!_disposed) NotifyStateChanged();
    }

    private async Task LoadCapabilityCandidatesAsync()
    {
        var result = await capabilityFacade.GetReferenceCandidatesAsync(ct: _lifetime.Token);
        if (_disposed) return;
        var error = result.WithoutData();
        var candidates = result.Data;
        if (result.IsFailure() || candidates is null)
        {
            SetError(error.Message ?? localizer["Error:Generic"]);
            return;
        }
        CapabilityCandidates = candidates.Where(candidate => candidate.IsEnabled).ToArray();
    }

    private async Task LoadKnowledgeBasesAsync()
    {
        if (!_options.ShowKnowledgeBaseSelector) return;
        var result = await knowledgeBaseFacade.GetAllAsync();
        if (_disposed) return;
        var error = result.WithoutData();
        var knowledgeBases = result.Data;
        if (result.IsFailure() || knowledgeBases is null)
        {
            SetError(error.Message ?? localizer["Error:Generic"]);
            return;
        }
        KnowledgeBases = knowledgeBases;
    }

    /// <summary>Updates knowledge retrieval tools for the next request.</summary>
    public async Task SetSelectedKnowledgeBasesAsync(List<string> ids)
    {
        if (IsInputBlocked || IsSending || IsUploading) return;
        var selection = ids.ToList();
        if (CurrentSession is { } session)
        {
            var result = await chatFacade.UpdateRuntimeContextAsync(session, BuildRuntimeContext(selection));
            var error = result;
            if (result.IsFailure()) { SetError(error.Message); return; }
        }
        SelectedKnowledgeBaseIds = selection;
        NotifyStateChanged();
    }
}
