using Monica.Core.Results;

namespace Monica.AI.UI.Chat.State;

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
        var candidates = result.Data;
        if (result.IsFailure() || candidates is null)
        {
            CapabilityCandidates = [];
            SetError(result.Message ?? localizer["Error:Generic"]);
            return;
        }
        CapabilityCandidates = candidates;
    }
}
