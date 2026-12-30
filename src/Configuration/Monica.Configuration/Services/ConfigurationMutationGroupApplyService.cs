using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Abstractions.Internal;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.Services.Support;
using Monica.Modules;

namespace Monica.Configuration.Services;

/// <summary>Validates local definitions and commits one atomic group before any notifications.</summary>
internal sealed class ConfigurationMutationGroupApplyService(
    IConfigurationStore store,
    IConfigurationDefinitionRegistry registry,
    ConfigurationTargetReader targets,
    ConfigurationValidator validator,
    ConfigurationObjectMaterializer materializer,
    ConfigurationEffectiveValueDocumentEditor editor,
    ConfigurationPathProjector pathProjector,
    IConfigurationReloadCoordinator reload,
    ConfigurationReloadNotificationDispatcher notifications,
    IOptions<ModuleConfigurationOption> options,
    ConfigurationSnapshotCoordinator? snapshots = null)
{
    internal async Task<ConfigurationMutationGroupValidationPreview> PreviewAsync(
        ConfigurationMutationGroupApplyRequest request, CancellationToken ct, bool historical = false,
        IReadOnlyDictionary<string, ConfigurationTargetDocument>? observedTargets = null)
    {
        var prepared = await PrepareAsync(request, ct, historical, observedTargets);
        return new()
        {
            Issues = prepared.Issues,
            Impact = prepared.Issues.Count == 0
                ? prepared.Definitions.SelectMany(d => d.Commands).Max(item => (ConfigurationChangeImpact?)item.Impact)
                : null
        };
    }

    internal async Task<ConfigurationMutationGroupApplyResult> ApplyAsync(
        ConfigurationMutationGroupApplyRequest request, CancellationToken ct, bool historical = false,
        IReadOnlyDictionary<string, ConfigurationTargetDocument>? observedTargets = null,
        IReadOnlyDictionary<string, long>? expectedVersions = null, string? revertsGroupId = null)
    {
        var prepared = await PrepareAsync(request, ct, historical, observedTargets);
        if (prepared.Issues.Count > 0)
        {
            var message = string.Join(Environment.NewLine, prepared.Issues.Select(ConfigurationRuntimeValidationMessageFormatter.FormatIssue));
            return new()
            {
                Status = ConfigurationMutationGroupApplyStatus.Rejected, Issues = prepared.Issues, Message = message,
                Outcomes = request.Commands.Select(command => new ConfigurationMutationOutcome
                { RequestId = command.RequestId, Status = ConfigurationMutationOutcomeStatus.Skipped, ErrorMessage = message }).ToArray()
            };
        }

        if (request.Commands.Count == 0 && expectedVersions is null)
            return new() { Status = ConfigurationMutationGroupApplyStatus.Applied };

        var group = prepared.Group with
        {
            DefinitionKeys = prepared.Definitions.Select(d => d.Target.Definition.DefinitionKey).ToArray(),
            MutationCount = request.Commands.Count,
            RevertsGroupId = revertsGroupId
        };
        ConfigurationMutationBatchCommitResult committed;
        try
        {
            committed = await store.CommitAsync(new()
            {
                MutationGroup = group,
                ExpectedVersions = expectedVersions ?? new Dictionary<string, long>(),
                Snapshot = snapshots?.ForGroup(group),
                Items = prepared.Definitions.Select(d => new ConfigurationMutationBatchCommitItem
                {
                    SaveRequest = new()
                    {
                        Definition = d.Target.Definition, Json = d.RawJson,
                        ExpectedVersion = SharedVersion(d.Commands.Select(item => item.Command.ExpectedVersion)) ?? d.Target.Version ?? 0,
                        Context = request.Context
                    },
                    Histories = d.Histories
                }).ToArray()
            }, ct);
        }
        catch (ConfigurationConcurrencyConflictException conflict)
        {
            return new()
            {
                Status = ConfigurationMutationGroupApplyStatus.Conflict, Message = conflict.Message,
                Outcomes = request.Commands.Select(command => new ConfigurationMutationOutcome
                {
                    RequestId = command.RequestId, Status = ConfigurationMutationOutcomeStatus.Failed, ErrorMessage = conflict.Message
                }).ToArray()
            };
        }

        if (committed.Documents.Count == 0) return new() { Status = ConfigurationMutationGroupApplyStatus.Applied };
        var outcomes = new Dictionary<string, ConfigurationMutationOutcome>(StringComparer.Ordinal);
        foreach (var definition in prepared.Definitions)
        {
            var saved = committed.Documents[definition.Target.Definition.DefinitionKey]!;
            AddApplied(outcomes, definition, saved.Version, saved.LastModifiedTime);
        }

        // A cancelled HTTP request cannot turn a durable write into a failed command.
        var warnings = new List<ConfigurationPostCommitIssue>();
        try
        {
            await reload.ReloadDefinitionsAsync(group.DefinitionKeys, CancellationToken.None);
        }
        catch (Exception exception)
        {
            warnings.Add(Issue(ConfigurationPostCommitIssueKind.LocalReload, "runtime",
                "Configuration was saved, but the local reload failed.", exception));
        }
        warnings.AddRange(await notifications.DispatchAsync(new ConfigurationReloadSignal
        {
            SignalId = Guid.CreateVersion7().ToString("D"), OriginInstanceId = options.Value.InstanceId,
            StoreKey = store.Descriptor.StoreKey, Kind = ConfigurationReloadSignalKind.DefinitionsChanged,
            Definitions = committed.Documents.Select(item => new ConfigurationReloadDefinitionVersion
            {
                DefinitionKey = item.Key, Version = item.Value!.Version
            }).ToArray()
        }, "mutation_group", CancellationToken.None));
        return new()
        {
            Status = ConfigurationMutationGroupApplyStatus.Applied, MutationGroup = group, PostCommitIssues = warnings,
            Outcomes = request.Commands.Select(command => outcomes[command.RequestId]).ToArray()
        };
    }

    private async Task<PreparedGroup> PrepareAsync(ConfigurationMutationGroupApplyRequest request, CancellationToken ct,
        bool historical, IReadOnlyDictionary<string, ConfigurationTargetDocument>? observedTargets)
    {
        var issues = new List<ConfigurationValidationIssue>();
        var prepared = new List<PreparedDefinition>();
        var groupId = request.Context.MutationGroupId ?? Guid.CreateVersion7().ToString("D");
        var group = new ConfigurationMutationGroup
        {
            GroupId = groupId, Label = request.Label, Reason = request.Reason ?? request.Context.Reason,
            ModifierId = request.Context.ModifierId, ModifierName = request.Context.ModifierName, CreatedTime = DateTimeOffset.UtcNow
        };
        if (request.Commands.Select(command => command.RequestId).Distinct(StringComparer.Ordinal).Count() != request.Commands.Count)
            throw new ArgumentException("Mutation request IDs must be unique.");

        var grouped = request.Commands.GroupBy(command => command.DefinitionKey, StringComparer.OrdinalIgnoreCase).ToArray();
        var affected = new List<ConfigurationDefinition>();
        foreach (var commands in grouped)
        {
            if (!registry.TryGet(commands.Key, out var definition) || definition is not { Kind: ConfigurationKind.Managed })
            {
                issues.Add(new() { DefinitionKey = commands.Key, LogicalPath = LogicalPath.Root,
                    Code = ConfigurationValidationIssueCode.InvalidPath, Message = $"Definition '{commands.Key}' is not an active Managed definition." });
                continue;
            }
            affected.Add(definition);
        }

        if (issues.Count > 0) return new(group, prepared, issues);
        var documents = observedTargets ?? await targets.ReadAsync(affected, ct);
        var snapshot = targets.CaptureRuntime();
        var commandOrder = 0;
        foreach (var commands in grouped)
        {
            var target = documents[commands.Key];
            var definition = target.Definition;
            var json = target.RawJson;
            var histories = new List<ConfigurationValueHistory>();
            var normalizedCommands = new List<PreparedCommand>();
            var beforeIssues = issues.Count;
            foreach (var command in commands)
            {
                var path = ConfigurationSchemaNavigator.ResolvePath(definition.Root, command.LogicalPath);
                var fragment = command.Value.Json;
                if (historical && command.MutationKind == ConfigurationMutationKind.Set && path is not null)
                    fragment = ConfigurationObjectMaterializer.ProjectJson(definition with { Root = path.Node }, fragment);
                var fragmentIssues = validator.ValidateFragment(definition, command.LogicalPath, command.MutationKind, fragment);
                if (fragmentIssues.Count > 0)
                {
                    issues.AddRange(fragmentIssues);
                    continue;
                }
                var normalized = command with
                {
                    LogicalPath = path!.CanonicalPath,
                    Value = command.MutationKind == ConfigurationMutationKind.Set
                        ? ConfigurationRegexTextCodec.NormalizeStoredValue(path.Node, command.Value) : command.Value
                };
                try
                {
                    var old = editor.ReadValue(definition, json, normalized.LogicalPath);
                    if (!historical && normalized.MutationKind == ConfigurationMutationKind.Set)
                        normalized = normalized with
                        {
                            Value = ConfigurationEffectiveValueDocumentEditor.PreserveUnknownFields(path.Node, old, normalized.Value)
                        };
                    json = editor.ApplyMutation(definition, json, new()
                    {
                        DefinitionKey = definition.DefinitionKey, LogicalPath = normalized.LogicalPath,
                        MutationKind = normalized.MutationKind, Value = normalized.Value
                    });
                    histories.Add(new()
                    {
                        HistoryId = $"{groupId}:{commandOrder++:D8}", DefinitionKey = definition.DefinitionKey,
                        LogicalPath = normalized.LogicalPath, ConfigurationPath = pathProjector.Project(definition.SectionPath, normalized.LogicalPath),
                        MutationKind = normalized.MutationKind,
                        State = normalized.MutationKind == ConfigurationMutationKind.Remove ? ConfigurationValueState.Removed : ConfigurationValueState.Active,
                        OldValue = old, NewValue = normalized.MutationKind == ConfigurationMutationKind.Remove
                            ? ConfigurationStoredValue.Null : editor.ReadValue(definition, json, normalized.LogicalPath) ?? normalized.Value,
                        ModifiedTime = group.CreatedTime, ModifierId = group.ModifierId, ModifierName = group.ModifierName,
                        Reason = group.Reason, MutationGroupId = groupId
                    });
                    normalizedCommands.Add(new(normalized, path.Node.Impact));
                }
                catch (ConfigurationValidationFailedException exception)
                {
                    issues.Add(new() { DefinitionKey = definition.DefinitionKey, LogicalPath = command.LogicalPath,
                        Code = ConfigurationValidationIssueCode.InvalidPath, Message = exception.Message });
                }
            }

            if (issues.Count != beforeIssues) continue;
            using var candidate = (ConfigurationRoot)ConfigurationTargetReader.CreateCandidate(target, json, snapshot);
            object instance;
            try { instance = materializer.Materialize(definition, candidate); }
            catch (Exception exception)
            {
                issues.Add(ConfigurationValidator.InvalidType(definition.DefinitionKey, LogicalPath.Root, exception.GetBaseException().Message));
                continue;
            }
            issues.AddRange(validator.Validate(instance));

            prepared.Add(new(target, json, normalizedCommands, histories));
        }
        return new(group, prepared, issues);
    }

    private static long? SharedVersion(IEnumerable<long?> versions)
    {
        var distinct = versions.OfType<long>().Distinct().ToArray();
        if (distinct.Length > 1) throw new ConfigurationConcurrencyConflictException("Commands for the same document have different expected versions.");
        return distinct.Length == 0 ? null : distinct[0];
    }

    private static void AddApplied(Dictionary<string, ConfigurationMutationOutcome> outcomes, PreparedDefinition prepared,
        long version, DateTimeOffset modifiedTime)
    {
        foreach (var (command, impact) in prepared.Commands)
        {
            var definition = prepared.Target.Definition;
            outcomes[command.RequestId] = new()
            {
                RequestId = command.RequestId, Status = ConfigurationMutationOutcomeStatus.Applied,
                Result = new()
                {
                    DefinitionKey = definition.DefinitionKey, LogicalPath = command.LogicalPath,
                    NewVersion = version, ModifiedTime = modifiedTime, Impact = impact
                }
            };
        }
    }

    private static ConfigurationPostCommitIssue Issue(ConfigurationPostCommitIssueKind kind, string source, string message, Exception exception) =>
        new() { Kind = kind, Source = source, Message = message, Detail = exception.ToString() };

    private readonly record struct PreparedCommand(ConfigurationMutationCommand Command, ConfigurationChangeImpact Impact);
    private sealed record PreparedDefinition(ConfigurationTargetDocument Target, string? RawJson,
        IReadOnlyList<PreparedCommand> Commands, IReadOnlyList<ConfigurationValueHistory> Histories);
    private sealed record PreparedGroup(ConfigurationMutationGroup Group, IReadOnlyList<PreparedDefinition> Definitions,
        IReadOnlyList<ConfigurationValidationIssue> Issues);
}
