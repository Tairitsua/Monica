using Monica.Configuration.Models;
using Monica.Configuration.UI.State;
using Monica.Core.Results;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationReviewCommands
{
    /// <summary>
    /// Builds mutation commands strictly from the frozen concurrency tokens captured on each staged change.
    /// </summary>
    internal static Result<IReadOnlyList<ConfigurationMutationCommand>> BuildCommands(
        IReadOnlyList<PendingChange> changes,
        string missingSourceText,
        string missingRevisionText,
        string driftedBaselineText)
    {
        if (changes.Any(static change => change.IsBaselineDrifted))
        {
            return Result.Failure<IReadOnlyList<ConfigurationMutationCommand>>(driftedBaselineText);
        }

        var commands = new List<ConfigurationMutationCommand>(changes.Count);
        foreach (var change in changes)
        {
            ConfigurationMutationTarget target;
            if (change.TargetKind == ConfigurationMutationTargetKind.ExternalConfigurationSource)
            {
                if (string.IsNullOrWhiteSpace(change.SourceKey))
                {
                    return Result.Failure<IReadOnlyList<ConfigurationMutationCommand>>(missingSourceText);
                }

                if (string.IsNullOrWhiteSpace(change.ExpectedSourceRevision))
                {
                    return Result.Failure<IReadOnlyList<ConfigurationMutationCommand>>(missingRevisionText);
                }

                target = new ConfigurationExternalSourceMutationTarget
                {
                    SourceKey = change.SourceKey,
                    ExpectedRevision = change.ExpectedSourceRevision
                };
            }
            else
            {
                target = new ConfigurationEffectiveStoreMutationTarget
                {
                    ExpectedVersion = change.ExpectedValueVersion
                };
            }

            commands.Add(new ConfigurationMutationCommand
            {
                RequestId = change.RequestId,
                DefinitionKey = change.DefinitionKey,
                LogicalPath = change.LogicalPath,
                MutationKind = change.MutationKind,
                Value = change.NewValue,
                ExpectedSchemaVersion = change.ExpectedSchemaVersion,
                ExpectedSchemaHash = change.ExpectedSchemaHash,
                Target = target
            });
        }

        return Result.Success<IReadOnlyList<ConfigurationMutationCommand>>(commands);
    }
}
