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

/// <summary>Prepares each definition once and commits each distinct physical target within its own atomic boundary.</summary>
internal sealed class ConfigurationMutationGroupApplyService(
    IConfigurationStore store,
    ConfigurationDefinitionResolver resolver,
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
        return new() { Issues = prepared.Issues };
    }

    internal async Task<ConfigurationMutationGroupApplyResult> ApplyAsync(
        ConfigurationMutationGroupApplyRequest request, CancellationToken ct, bool historical = false,
        IReadOnlyDictionary<string, ConfigurationTargetDocument>? observedTargets = null)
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

        if (request.Commands.Count == 0) return new() { Status = ConfigurationMutationGroupApplyStatus.Applied };
        var groups = prepared.Definitions.GroupBy(definition => definition.Target.SourceKey, StringComparer.OrdinalIgnoreCase).ToArray();
        var outcomes = new Dictionary<string, ConfigurationMutationOutcome>(StringComparer.Ordinal);
        var targetOutcomes = new List<ConfigurationMutationTargetOutcome>();
        var appliedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var postCommit = new List<ConfigurationPostCommitIssue>();
        ConfigurationMutationGroup? persistedGroup = null;
        var group = prepared.Group;
        var scope = snapshots is null ? [] : await snapshots.SelectAsync(
            prepared.Definitions.Select(item => item.Target.Definition.DefinitionKey).ToArray(), ct);
        var atomicCapture = scope.Length > 0 && groups.Length == 1 && groups[0].First().Target.Source is null
            && scope.All(targets.IsStoreTarget);

        foreach (var targetGroup in groups)
        {
            var definitions = targetGroup.ToArray();
            var requestIds = definitions.SelectMany(definition => definition.Commands.Select(command => command.RequestId)).ToArray();
            var nextGroup = group with
            {
                DefinitionKeys = appliedKeys.Concat(definitions.Select(definition => definition.Target.Definition.DefinitionKey)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                MutationCount = outcomes.Values.Count(outcome => outcome.Status == ConfigurationMutationOutcomeStatus.Applied) + requestIds.Length
            };
            nextGroup = nextGroup with { Status = nextGroup.MutationCount == request.Commands.Count
                ? ConfigurationMutationGroupStatus.Applied : ConfigurationMutationGroupStatus.PartiallyApplied };
            try
            {
                if (definitions[0].Target.Source is { } file)
                {
                    var expectedRevision = SharedRevision(definitions.SelectMany(definition => definition.Commands).Select(command => command.ExpectedRevision));
                    var revision = await ConfigurationJsonFileSourceWriter.CommitAsync(file, expectedRevision,
                        definitions.Select(definition => (definition.Target.Definition.SectionPath, definition.RawJson)).ToArray(), ct);
                    foreach (var definition in definitions)
                        AddApplied(outcomes, definition, null, revision, group.CreatedTime);

                    // The file rename is already durable. The independent metadata store can only report audit failure.
                    try
                    {
                        await store.CommitAsync(new()
                        {
                            MutationGroup = nextGroup, Histories = definitions.SelectMany(definition => definition.Histories).ToArray()
                        }, ct);
                    }
                    catch (Exception exception)
                    {
                        postCommit.Add(Issue(ConfigurationPostCommitIssueKind.AuditFinalization, file.SourceKey,
                            "Configuration was saved, but its audit records could not be persisted.", exception));
                    }
                }
                else
                {
                    var batch = new ConfigurationMutationBatchCommitRequest
                    {
                        MutationGroup = nextGroup,
                        Items = definitions.Select(definition => new ConfigurationMutationBatchCommitItem
                        {
                            RequestIds = definition.Commands.Select(command => command.RequestId).ToArray(),
                            SaveRequest = new()
                            {
                                Definition = definition.Target.Definition, Json = definition.RawJson,
                                ExpectedVersion = SharedVersion(definition.Commands.Select(command => command.ExpectedVersion)),
                                Context = request.Context
                            },
                            Histories = definition.Histories
                        }).ToArray()
                    };
                    var result = atomicCapture
                        ? await snapshots!.CommitAsync(batch, scope, ct)
                        : await store.CommitAsync(batch, ct);
                    foreach (var definition in definitions)
                    {
                        var saved = result.Documents.GetValueOrDefault(definition.Target.Definition.DefinitionKey);
                        AddApplied(outcomes, definition, saved?.Version, null, saved?.LastModifiedTime ?? group.CreatedTime);
                    }
                }
                persistedGroup = nextGroup;
                appliedKeys.UnionWith(definitions.Select(definition => definition.Target.Definition.DefinitionKey));
                targetOutcomes.Add(new()
                {
                    TargetSourceKey = targetGroup.Key, RequestIds = requestIds, Status = ConfigurationMutationOutcomeStatus.Applied
                });
            }
            catch (Exception exception) when (exception is not OperationCanceledException || appliedKeys.Count > 0)
            {
                foreach (var requestId in requestIds)
                    outcomes[requestId] = new() { RequestId = requestId, Status = ConfigurationMutationOutcomeStatus.Failed, ErrorMessage = exception.Message };
                targetOutcomes.Add(new()
                {
                    TargetSourceKey = targetGroup.Key, RequestIds = requestIds, Status = ConfigurationMutationOutcomeStatus.Failed,
                    ErrorMessage = exception.Message, IsConflict = exception is ConfigurationConcurrencyConflictException
                });
            }
        }

        if (persistedGroup is not null)
        {
            if (!atomicCapture && scope.Any(definition => appliedKeys.Contains(definition.DefinitionKey)))
            {
                try { await snapshots!.CaptureAsync(scope, persistedGroup, null, CancellationToken.None); }
                catch (Exception exception)
                {
                    postCommit.Add(Issue(ConfigurationPostCommitIssueKind.SnapshotCapture, store.Descriptor.StoreKey,
                        "Configuration was saved, but snapshot capture failed.", exception));
                }
            }

            try
            {
                // The target is durable. A disconnected caller cannot cancel publishing this revision.
                await reload.ReloadRuntimeConfigurationAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                postCommit.Add(Issue(ConfigurationPostCommitIssueKind.LocalReload, "runtime",
                    "Configuration was saved, but the local reload failed.", exception));
            }
            postCommit.AddRange(await notifications.DispatchAsync(new ConfigurationReloadSignal
            {
                SignalId = Guid.CreateVersion7().ToString("D"), OriginInstanceId = options.Value.InstanceId, StoreKey = store.Descriptor.StoreKey,
                Kind = ConfigurationReloadSignalKind.DefinitionsChanged,
                Definitions = appliedKeys.Select(key => new ConfigurationReloadDefinitionVersion { DefinitionKey = key }).ToArray()
            }, "mutation_group", CancellationToken.None));
        }
        var appliedCount = outcomes.Values.Count(outcome => outcome.Status == ConfigurationMutationOutcomeStatus.Applied);
        var status = appliedCount == request.Commands.Count ? ConfigurationMutationGroupApplyStatus.Applied
            : appliedCount > 0 ? ConfigurationMutationGroupApplyStatus.PartiallyApplied
            : targetOutcomes.Any(target => target.IsConflict) ? ConfigurationMutationGroupApplyStatus.Conflict
            : ConfigurationMutationGroupApplyStatus.Rejected;
        var errors = targetOutcomes.Select(target => target.ErrorMessage).OfType<string>().Concat(postCommit.Select(issue => issue.Message));
        return new()
        {
            Status = status, MutationGroup = persistedGroup, TargetOutcomes = targetOutcomes, PostCommitIssues = postCommit,
            Outcomes = request.Commands.Select(command => outcomes[command.RequestId]).ToArray(),
            Message = string.Join(Environment.NewLine, errors)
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
        var definitions = observedTargets is null
            ? await resolver.ResolveActiveAsync(grouped.Select(group => group.Key).ToArray(), ct)
            : observedTargets.Values.Select(target => target.Definition).ToDictionary(definition => definition.DefinitionKey, StringComparer.OrdinalIgnoreCase);
        var affected = new List<ConfigurationDefinition>();
        foreach (var commands in grouped)
        {
            if (!definitions.TryGetValue(commands.Key, out var definition) || definition.Kind == ConfigurationKind.Startup)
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
            var normalizedCommands = new List<ConfigurationMutationCommand>();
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
                        TargetKind = target.Kind, TargetSourceKey = target.SourceKey, MutationKind = normalized.MutationKind,
                        State = normalized.MutationKind == ConfigurationMutationKind.Remove ? ConfigurationValueState.Removed : ConfigurationValueState.Active,
                        OldValue = old, NewValue = normalized.MutationKind == ConfigurationMutationKind.Remove
                            ? ConfigurationStoredValue.Null : editor.ReadValue(definition, json, normalized.LogicalPath) ?? normalized.Value,
                        ModifiedTime = group.CreatedTime, ModifierId = group.ModifierId, ModifierName = group.ModifierName,
                        Reason = group.Reason, MutationGroupId = groupId
                    });
                    normalizedCommands.Add(normalized);
                }
                catch (ConfigurationValidationFailedException exception)
                {
                    issues.Add(new() { DefinitionKey = definition.DefinitionKey, LogicalPath = command.LogicalPath,
                        Code = ConfigurationValidationIssueCode.InvalidPath, Message = exception.Message });
                }
            }

            if (issues.Count != beforeIssues) continue;
            using var candidate = (ConfigurationRoot)ConfigurationTargetReader.CreateCandidate(target, json, snapshot);
            if (definition.Origin == ConfigurationDefinitionOrigin.LocalScan)
            {
                object instance;
                try { instance = materializer.Materialize(definition, candidate); }
                catch (Exception exception)
                {
                    issues.Add(ConfigurationValidator.InvalidType(definition.DefinitionKey, LogicalPath.Root, exception.GetBaseException().Message));
                    continue;
                }
                issues.AddRange(validator.Validate(instance));
            }
            else
                issues.AddRange(validator.ValidatePortable(definition, materializer.ReadConfigurationJson(definition, candidate)));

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

    private static string? SharedRevision(IEnumerable<string?> revisions)
    {
        var distinct = revisions.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (distinct.Length > 1) throw new ConfigurationConcurrencyConflictException("Commands for the same JSON file have different expected revisions.");
        return distinct.FirstOrDefault();
    }

    private static void AddApplied(Dictionary<string, ConfigurationMutationOutcome> outcomes, PreparedDefinition prepared,
        long? version, string? revision, DateTimeOffset modifiedTime)
    {
        foreach (var command in prepared.Commands)
        {
            var definition = prepared.Target.Definition;
            var behavior = ConfigurationSchemaNavigator.ResolvePath(definition.Root, command.LogicalPath)?.ReloadBehaviorOverride ?? definition.ReloadBehavior;
            outcomes[command.RequestId] = new()
            {
                RequestId = command.RequestId, Status = ConfigurationMutationOutcomeStatus.Applied,
                Result = new()
                {
                    DefinitionKey = definition.DefinitionKey, LogicalPath = command.LogicalPath, TargetSourceKey = prepared.Target.SourceKey,
                    NewVersion = version, NewRevision = revision, ModifiedTime = modifiedTime, RequiresRestart = behavior.RequiresProcessRestart()
                }
            };
        }
    }

    private static ConfigurationPostCommitIssue Issue(ConfigurationPostCommitIssueKind kind, string source, string message, Exception exception) =>
        new() { Kind = kind, Source = source, Message = message, Detail = exception.ToString() };

    private sealed record PreparedDefinition(ConfigurationTargetDocument Target, string? RawJson,
        IReadOnlyList<ConfigurationMutationCommand> Commands, IReadOnlyList<ConfigurationValueHistory> Histories);
    private sealed record PreparedGroup(ConfigurationMutationGroup Group, IReadOnlyList<PreparedDefinition> Definitions,
        IReadOnlyList<ConfigurationValidationIssue> Issues);
}
