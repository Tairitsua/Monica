using Monica.Configuration.Models;
using Monica.Configuration.UI.State;

namespace Monica.Configuration.UI.Models;

public sealed record SaveMutationGroupDialogResult
{
    public bool DockReviewRequested { get; init; }
    public bool ReloadRequested { get; init; }
    public ConfigurationMutationGroupApplyResult? ApplyResult { get; init; }
    public ConfigurationValidationIssue? JumpTarget { get; init; }
    public PendingChange? JumpChangeTarget { get; init; }
}
