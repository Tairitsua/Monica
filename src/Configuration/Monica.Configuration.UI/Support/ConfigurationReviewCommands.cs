using Monica.Configuration.Models;
using Monica.Configuration.UI.State;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationReviewCommands
{
    internal static ConfigurationMutationGroupApplyRequest Build(string label, string? reason, IReadOnlyList<PendingChange> changes) =>
        new() { Label = label, Reason = reason, Commands = changes.Select(change => change.ToCommand()).ToArray() };
}
