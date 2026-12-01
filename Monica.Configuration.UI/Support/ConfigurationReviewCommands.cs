using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Configuration.UI.State;
using Monica.Core.Results;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationReviewCommands
{
    internal static async Task<Result<IReadOnlyList<ConfigurationMutationCommand>>> BuildCommandsAsync(ConfigurationFacade facade, IReadOnlyList<PendingChange> changes, string missingSourceText)
    {
        var revisions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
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

                if (!revisions.TryGetValue(change.SourceKey, out var revision))
                {
                    var revisionResult = await facade.GetSourceRevisionAsync(change.SourceKey);
                    revision = revisionResult.Data;
                    if (revisionResult.IsFailure())
                    {
                        return Result.FromFailure<IReadOnlyList<ConfigurationMutationCommand>>(revisionResult);
                    }

                    revisions[change.SourceKey] = revision;
                }

                target = new ConfigurationExternalSourceMutationTarget
                {
                    SourceKey = change.SourceKey,
                    ExpectedRevision = revision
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
                Target = target
            });
        }

        return Result.Success<IReadOnlyList<ConfigurationMutationCommand>>(commands);
    }
}
