using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Abstractions.Internal;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Models.Internal;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using Monica.Core;
using Monica.Core.Configuration;
using Monica.Core.Results;

namespace Monica.Configuration.Facades;

/// <summary>Host-facing boundary for configuration inspection, edits, history, and maintenance.</summary>
/// <remarks>Resolve in the caller scope. Value-bearing reads require View and separately check ViewSensitive.
/// Only authorized diagnostic requests receive raw sources and debug entries.</remarks>
public sealed class ConfigurationFacade(IServiceProvider services, IPermissionAuthorizer authorizer)
{
    private IConfigurationStore Store => services.GetRequiredService<IConfigurationStore>();
    private ConfigurationDefinitionResolver Resolver => services.GetRequiredService<ConfigurationDefinitionResolver>();
    private ConfigurationEffectiveStateReader States => services.GetRequiredService<ConfigurationEffectiveStateReader>();
    private ConfigurationMutationGroupApplyService Mutations => services.GetRequiredService<ConfigurationMutationGroupApplyService>();
    private ConfigurationUnifiedVersionService Versions => services.GetRequiredService<ConfigurationUnifiedVersionService>();
    private ConfigurationRollbackService Rollback => services.GetRequiredService<ConfigurationRollbackService>();
    private IConfigurationSourceInspector sourceInspector => services.GetRequiredService<IConfigurationSourceInspector>();
    private IConfigurationDefinitionRegistry definitionRegistry => services.GetRequiredService<IConfigurationDefinitionRegistry>();
    private ConfigurationRuntimeContext runtimeContext => services.GetRequiredService<ConfigurationRuntimeContext>();
    private ConfigurationDefinitionLifecycleService Lifecycle => new(definitionRegistry, Store, Resolver, runtimeContext);

    /// <summary>Static host composition fact. Store data is available only through authorized operations.</summary>
    public bool HasManagedStore => services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IConfigurationStore));
    /// <summary>Frozen host activation constraint, independent of the caller’s permissions.</summary>
    public string? MaintenanceReadOnlyReason => runtimeContext.MaintenanceReadOnlyReason;

    /// <summary>Reads the frozen Core debug-policy state without accessing a store.</summary>
    public Task<Result<ApplicationDebugModeState>> GetDebugModeStateAsync() =>
        ReadAsync(() => Task.FromResult(services.GetRequiredService<MonicaApplication>().GetDebugModeState()));

    public Task<Result<IReadOnlyList<ConfigurationDefinitionSummary>>> GetDefinitionsAsync() =>
        ReadAsync<IReadOnlyList<ConfigurationDefinitionSummary>>(async () =>
            (await Resolver.GetMergedDefinitionsAsync(CancellationToken.None)).Select(ToSummary).ToArray());

    public Task<Result<ConfigurationDefinitionCatalog>> GetDefinitionCatalogAsync() => ReadAsync(async () =>
    {
        var snapshot = await Resolver.GetDiagnosticCatalogAsync(CancellationToken.None);
        return new ConfigurationDefinitionCatalog { Definitions = snapshot.Entries.Select(ToSummary).ToArray(), StoreDiagnostic = snapshot.StoreDiagnostic is { } diagnostic
                ? diagnostic with { Message = "The configuration store is unavailable." } : null };
    });

    /// <summary>Gets all current Managed definition publishers in one store query.</summary>
    public Task<Result<IReadOnlyDictionary<string, IReadOnlyList<ConfigurationDefinitionPublisherState>>>> GetDefinitionPublishersAsync(
        CancellationToken cancellationToken = default) => ReadAsync(async () =>
    {
        var definitions = (await Resolver.GetMergedDefinitionsAsync(cancellationToken)).Where(definition => definition.Kind == ConfigurationKind.Managed);
        if (!HasManagedStore) return new Dictionary<string, IReadOnlyList<ConfigurationDefinitionPublisherState>>(StringComparer.OrdinalIgnoreCase);
        return await Store.GetDefinitionPublisherStatesAsync(definitions.Select(definition => definition.DefinitionKey).ToArray(), cancellationToken);
    }, ct: cancellationToken);

    public Task<Result<ConfigurationDefinitionDetail>> GetDefinitionAsync(string definitionKey) => ReadAsync(async () =>
        new ConfigurationDefinitionDetail { Definition = await Resolver.GetRequiredForReadAsync(definitionKey, CancellationToken.None) });

    public Task<Result<ConfigurationDefinitionState>> GetDefinitionStateAsync(string definitionKey) => ReadAsync(async () =>
        await States.ReadDefinitionAsync(await Resolver.GetRequiredForReadAsync(definitionKey, CancellationToken.None), CancellationToken.None),
            redact: ConfigurationReadProjection.State);

    public Task<Result<IReadOnlyList<ConfigurationDefinitionState>>> GetDefinitionStatesAsync() => ReadAsync(async () =>
        await States.ReadDefinitionsAsync(await Resolver.GetMergedDefinitionsAsync(CancellationToken.None), CancellationToken.None),
            redact: rows => rows.Select(ConfigurationReadProjection.State).ToArray());

    /// <summary>Reads only the selected active definition states in one batch.</summary>
    public Task<Result<IReadOnlyList<ConfigurationDefinitionState>>> GetDefinitionStatesAsync(
        IReadOnlyCollection<string> definitionKeys, CancellationToken cancellationToken = default) => ReadAsync(async () =>
        await States.ReadDefinitionsAsync(
            (await Resolver.ResolveActiveAsync(definitionKeys.ToArray(), cancellationToken)).Values.ToArray(), cancellationToken),
            redact: rows => rows.Select(ConfigurationReadProjection.State).ToArray(), ct: cancellationToken);

    public Task<Result<ConfigurationEffectiveValue>> GetEffectiveValueAsync(string definitionKey, LogicalPath logicalPath) => ReadAsync(async () =>
        await States.ReadValueAsync(await Resolver.GetRequiredForReadAsync(definitionKey, CancellationToken.None), logicalPath, CancellationToken.None),
            redact: value => ConfigurationReadProjection.Value(value, definitionRegistry));

    public Task<Result<ConfigurationValidationReport>> GetRuntimeValidationReportAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadAsync(() => Task.FromResult(services.GetRequiredService<ConfigurationRuntimeValidationService>().GetReport()),
            redact: ConfigurationReadProjection.Report, ct: cancellationToken);
    }

    public Task<Result<ConfigurationReloadStatusReport>> GetRuntimeReloadStatusAsync() =>
        ReadAsync(() => services.GetRequiredService<IConfigurationRuntimeReloadService>().GetStatusAsync(CancellationToken.None),
            redact: ConfigurationReadProjection.Reload);

    public Task<Result<ConfigurationReloadStatusReport>> ReloadRuntimeConfigurationAsync() =>
        ReadAsync(() => services.GetRequiredService<IConfigurationRuntimeReloadService>().ReloadAsync(CancellationToken.None),
            ConfigurationPermissions.Reload, redact: ConfigurationReadProjection.Reload);

    public Task<Result<ConfigurationReloadBroadcastResult>> BroadcastReloadAllAsync() =>
        ReadAsync(async () =>
        {
            var result = await services.GetRequiredService<IConfigurationReloadBroadcastService>().BroadcastAllAsync(CancellationToken.None);
            return result with { PostCommitIssues = ConfigurationReadProjection.PostCommit(result.PostCommitIssues) };
        }, ConfigurationPermissions.Reload);

    public Task<Result<ConfigurationStorageOverview>> GetStorageOverviewAsync() => ReadAsync(() =>
    {
        var notifiers = services.GetServices<IConfigurationChangeNotifier>().Select(notifier =>
            new ConfigurationNotifierDescriptor(notifier.GetType().Name, notifier.Channel)).ToArray();
        return Task.FromResult(new ConfigurationStorageOverview
        {
            Store = Store.Descriptor, HasChangeNotifier = notifiers.Length > 0, Notifiers = notifiers
        });
    });

    public Task<Result<ConfigurationDefinitionPublicationOverview>> GetDefinitionPublicationOverviewAsync(string definitionKey, int limit = 20) =>
        ReadAsync(async () => Lifecycle.EnrichWithLocalRegistration(await Store.GetDefinitionPublicationOverviewAsync(definitionKey, limit, CancellationToken.None)));

    public Task<Result<ConfigurationDefinitionChangeImpact>> GetDefinitionChangeImpactAsync(IReadOnlyCollection<ConfigurationParameterChangeTarget> targets) =>
        ReadAsync(() => services.GetRequiredService<IConfigurationDefinitionChangeImpactService>().GetImpactAsync(targets, CancellationToken.None));

    public Task<Result<ConfigurationDefinitionPurgePreview>> PreviewDefinitionPurgeAsync(string definitionKey) =>
        ReadAsync(() => Lifecycle.PreviewPurgeAsync(definitionKey, CancellationToken.None));

    public Task<Result> PurgeDefinitionAsync(ConfigurationDefinitionPurgeRequest request) =>
        WriteAsync(() => Lifecycle.PurgeAsync(request, CancellationToken.None));

    public Task<Result<IReadOnlyList<ConfigurationStoreState>>> GetStoreStatesAsync() =>
        ReadAsync(() => Task.FromResult(services.GetRequiredService<IConfigurationStoreStateTracker>().GetStates()),
            redact: states => states.Select(state => state with { LastError = null }).ToArray());

    public Task<Result<IReadOnlyList<ConfigurationSourceDescriptor>>> GetConfigurationSourcesAsync() =>
        ReadAsync(() => Task.FromResult(sourceInspector.GetSources()),
            redact: rows => rows.Select(source => ConfigurationReadProjection.Descriptor(source)).ToArray());

    public Task<Result<IReadOnlyList<ConfigurationSourceInventory>>> GetConfigurationSourceInventoriesAsync() =>
        ReadAsync(() => sourceInspector.GetSourceInventoriesAsync(CancellationToken.None),
            redact: rows => rows.Select(ConfigurationReadProjection.Inventory).ToArray());

    public Task<Result<IReadOnlyList<ConfigurationDefinitionSourceContribution>>> GetDefinitionSourceContributionsAsync(string definitionKey) =>
        ReadAsync(async () => sourceInspector.GetDefinitionContributions(await Resolver.GetRequiredForReadAsync(definitionKey, CancellationToken.None)),
            redact: rows => rows.Select(row => row with { Source = ConfigurationReadProjection.Descriptor(row.Source) }).ToArray());

    public Task<Result<ConfigurationSourceChain>> GetSourceChainAsync(string definitionKey, LogicalPath logicalPath) =>
        ReadAsync(async () => sourceInspector.GetSourceChain(await Resolver.GetRequiredForReadAsync(definitionKey, CancellationToken.None), logicalPath),
            redact: chain => ConfigurationReadProjection.Chain(chain, definitionRegistry));

    public Task<Result<IReadOnlyList<ConfigurationSourceChain>>> GetSourceChainsAsync(string definitionKey, IReadOnlyList<LogicalPath> logicalPaths) =>
        ReadAsync(async () => sourceInspector.GetSourceChains(await Resolver.GetRequiredForReadAsync(definitionKey, CancellationToken.None), logicalPaths),
            redact: rows => rows.Select(chain => ConfigurationReadProjection.Chain(chain, definitionRegistry)).ToArray());

    public Task<Result<ConfigurationSourceFileView>> GetSourceFileViewAsync(string sourceKey) =>
        ReadAsync(() => sourceInspector.GetSourceFileViewAsync(sourceKey, CancellationToken.None),
            ConfigurationPermissions.ViewSensitive);

    public Task<Result<string>> GetDebugViewAsync() =>
        ReadAsync(() => Task.FromResult(runtimeContext.Root?.GetDebugView() ?? string.Empty),
            ConfigurationPermissions.ViewSensitive);

    /// <summary>Previews the current effective candidate once without persisting the target patches.</summary>
    public Task<Result<ConfigurationMutationGroupValidationPreview>> PreviewMutationGroupAsync(
        ConfigurationMutationGroupApplyRequest request, CancellationToken cancellationToken = default) =>
        ReadAsync(() => Mutations.PreviewAsync(request, cancellationToken),
            ConfigurationPermissions.Edit, redact: preview => preview with { Issues = ConfigurationReadProjection.Issues(preview.Issues) }, ct: cancellationToken);

    /// <summary>Commits definition edits to their configured write targets and returns validation, concurrency and post-commit outcomes.</summary>
    public Task<Result<ConfigurationMutationGroupApplyResult>> ApplyMutationGroupAsync(
        ConfigurationMutationGroupApplyRequest request, CancellationToken cancellationToken = default) =>
        ApplyAsync(context => Mutations.ApplyAsync(request with { Context = context }, cancellationToken), cancellationToken);

    public Task<Result<ConfigurationMutationGroupApplyResult>> MutateAsync(ConfigurationMutationRequest request,
        CancellationToken cancellationToken = default) => ApplyMutationGroupAsync(new()
    {
        Label = $"Edit {request.DefinitionKey}", Reason = request.Reason, Commands = [new ConfigurationMutationCommand
        {
            RequestId = Guid.CreateVersion7().ToString("D"), DefinitionKey = request.DefinitionKey, LogicalPath = request.LogicalPath,
            MutationKind = request.MutationKind, Value = request.Value, ExpectedVersion = request.ExpectedVersion, ExpectedRevision = request.ExpectedRevision
        }]
    }, cancellationToken);

    public Task<Result<IReadOnlyList<ConfigurationValueHistory>>> GetHistoryAsync(string definitionKey, LogicalPath logicalPath) =>
        ReadAsync(async () =>
        {
            if (definitionRegistry.TryGet(definitionKey, out var definition) && definition!.Kind == ConfigurationKind.Startup)
                throw new InvalidOperationException("Startup configuration has no managed value history. Use the global audit query.");
            return await Store.QueryHistoryAsync(null, null, definitionKey, logicalPath, null, CancellationToken.None);
        }, redact: rows => rows.Select(row => ConfigurationReadProjection.History(row, definitionRegistry)).ToArray());

    public Task<Result<IReadOnlyList<ConfigurationValueHistory>>> QueryHistoryAsync(DateTimeOffset? from = null, DateTimeOffset? to = null,
        string? definitionKey = null, LogicalPath? logicalPath = null, string? mutationGroupId = null) =>
        ReadAsync(() => Store.QueryHistoryAsync(from, to, definitionKey, logicalPath, mutationGroupId, CancellationToken.None),
            redact: rows => rows.Select(row => ConfigurationReadProjection.History(row, definitionRegistry)).ToArray());

    public Task<Result<ConfigurationHistoryPageResult>> QueryHistoryPageAsync(ConfigurationHistoryPageRequest request,
        CancellationToken cancellationToken = default) => ReadAsync(() => Store.QueryHistoryPageAsync(request, cancellationToken),
            redact: page => page with { Items = page.Items.Select(row => ConfigurationReadProjection.History(row, definitionRegistry)).ToArray() }, ct: cancellationToken);

    /// <summary>Gets one value-history record by its identifier.</summary>
    public Task<Result<ConfigurationValueHistory>> GetHistoryByIdAsync(string historyId, CancellationToken cancellationToken = default) =>
        ReadAsync(async () => await Store.GetHistoryByIdAsync(historyId, cancellationToken)
            ?? throw new KeyNotFoundException($"Configuration history '{historyId}' was not found."),
            redact: row => ConfigurationReadProjection.History(row, definitionRegistry), ct: cancellationToken);

    public Task<Result<IReadOnlyList<ConfigurationMutationGroup>>> GetMutationGroupsAsync(DateTimeOffset? from = null, DateTimeOffset? to = null,
        string? definitionKey = null) => ReadAsync(() => Store.ListGroupsAsync(from, to, definitionKey, CancellationToken.None));

    public Task<Result<ConfigurationMutationGroupPageResult>> QueryMutationGroupsPageAsync(ConfigurationMutationGroupPageRequest request,
        CancellationToken cancellationToken = default) => ReadAsync(() => Store.QueryGroupsPageAsync(request, cancellationToken),
            ct: cancellationToken);

    public Task<Result<ConfigurationMutationGroup>> GetMutationGroupAsync(string groupId) => ReadAsync(async () =>
        await Store.GetGroupAsync(groupId, CancellationToken.None) ?? throw new KeyNotFoundException($"Mutation group '{groupId}' was not found."));

    public Task<Result<IReadOnlyList<ConfigurationValueHistory>>> GetGroupHistoryAsync(string groupId) =>
        QueryHistoryAsync(mutationGroupId: groupId);

    public Task<Result<IReadOnlyList<ConfigurationUnifiedVersionSummary>>> GetUnifiedVersionsAsync(DateTimeOffset? from = null,
        DateTimeOffset? to = null, string? definitionKey = null, int limit = 100) =>
        ReadAsync(() => Versions.ListVersionsAsync(from, to, definitionKey, limit, CancellationToken.None));

    public Task<Result<ConfigurationUnifiedVersionSnapshot>> GetUnifiedVersionAsync(long version) => ReadAsync(async () =>
        await Versions.GetVersionAsync(version, CancellationToken.None) ?? throw new KeyNotFoundException($"Unified version {version} was not found."),
            redact: ConfigurationReadProjection.Version);

    public Task<Result> DeleteUnifiedVersionAsync(long version) => WriteAsync(() => Versions.DeleteVersionAsync(version, CancellationToken.None));

    public Task<Result<ConfigurationUnifiedVersionComparison>> CompareUnifiedVersionsAsync(long originVersion, long targetVersion) =>
        ReadAsync(() => Versions.CompareVersionsAsync(originVersion, targetVersion, CancellationToken.None),
            redact: ConfigurationReadProjection.Comparison);

    public Task<Result<ConfigurationUnifiedVersionApplyPreview>> PreviewUnifiedVersionRollbackAsync(long version,
        CancellationToken cancellationToken = default) =>
        ReadAsync(() => Versions.PreviewRollbackAsync(version, cancellationToken),
            ConfigurationPermissions.Edit, redact: ConfigurationReadProjection.Rollback, ct: cancellationToken);

    public async Task<Result<ConfigurationUnifiedVersionRollbackResult>> RollbackUnifiedVersionAsync(
        ConfigurationUnifiedVersionRollbackRequest request, CancellationToken cancellationToken = default)
    {
        var result = await ExecuteEditAsync(async access =>
        {
            var committed = await Versions.RollbackToVersionAsync(request, access.Context, cancellationToken);
            var sensitive = access.Sensitive;
            return committed with
            {
                ApplyResult = ConfigurationReadProjection.Applied(committed.ApplyResult, sensitive),
                Results = committed.Results.Select(ConfigurationReadProjection.Mutation).ToArray()
            };
        }, cancellationToken);
        if (result.Data is { } rollback)
        {
            result.Status = Status(rollback.ApplyResult);
            result.Message = rollback.ApplyResult.Message;
        }
        return result;
    }

    public Task<Result<ConfigurationHistoryRollbackPreview>> PreviewHistoryRollbackAsync(
        IReadOnlyList<string> historyIds, CancellationToken cancellationToken = default) =>
        ReadAsync(() => Rollback.PreviewHistoriesAsync(historyIds, cancellationToken),
            ConfigurationPermissions.Edit, redact: preview => preview with { CurrentValuesByHistoryId = new Dictionary<string, ConfigurationStoredValue?>(), Issues = ConfigurationReadProjection.Issues(preview.Issues) }, ct: cancellationToken);

    public Task<Result<ConfigurationMutationGroupApplyResult>> RollbackHistoryAsync(string historyId, string? reason = null) =>
        RollbackHistoriesAsync([historyId], reason);

    public Task<Result<ConfigurationMutationGroupApplyResult>> RollbackHistoriesAsync(IReadOnlyList<string> historyIds, string? reason = null,
        CancellationToken cancellationToken = default) => ApplyAsync(context => Rollback.RollbackHistoriesAsync(historyIds, context with { Reason = reason }, cancellationToken), cancellationToken);

    public Task<Result<ConfigurationMutationGroupApplyResult>> RollbackGroupAsync(string groupId, string? reason = null,
        CancellationToken cancellationToken = default) => ApplyAsync(context => Rollback.RollbackGroupAsync(groupId, context with { Reason = reason }, cancellationToken), cancellationToken);

    private async Task<Result<T>> ExecuteEditAsync<T>(Func<ConfigurationAccess, Task<T>> operation, CancellationToken ct)
    {
        var access = await services.GetRequiredService<ConfigurationOperationAccess>().WriteAsync(ct);
        if (!access.Decision.IsAllowed) return access.Decision.ToFailure<T>();
        try { return Result.Success(await operation(access)); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return Result.Failure<T>(FailureMessage(exception), ErrorStatus(exception)); }
    }

    private async Task<Result<ConfigurationMutationGroupApplyResult>> ApplyAsync(
        Func<ConfigurationMutationContext, Task<ConfigurationMutationGroupApplyResult>> operation, CancellationToken cancellationToken)
    {
        var result = await ExecuteEditAsync(async access =>
            ConfigurationReadProjection.Applied(await operation(access.Context), access.Sensitive), cancellationToken);
        if (result.Data is { } applied)
        {
            result.Status = Status(applied);
            result.Message = applied.Message;
        }
        return result;
    }

    private static ResultStatus Status(ConfigurationMutationGroupApplyResult result) => result.Status switch
    {
        ConfigurationMutationGroupApplyStatus.Applied or ConfigurationMutationGroupApplyStatus.PartiallyApplied => ResultStatus.Ok,
        ConfigurationMutationGroupApplyStatus.Conflict => ResultStatus.Conflict,
        ConfigurationMutationGroupApplyStatus.Rejected when result.Issues.Count > 0 => ResultStatus.BadRequest,
        _ => ResultStatus.InternalError
    };

    private async Task<Result<T>> ReadAsync<T>(Func<Task<T>> operation,
        string permission = ConfigurationPermissions.View, Func<T, T>? redact = null, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(permission, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<T>();

        try
        {
            var data = await operation();
            if (redact is not null && !(await authorizer.AuthorizeAsync(ConfigurationPermissions.ViewSensitive, ct: ct)).IsAllowed)
                data = redact(data);
            return Result.Success(data);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return Result.Failure<T>(FailureMessage(exception), ErrorStatus(exception)); }
    }

    private async Task<Result> WriteAsync(Func<Task> operation)
    {
        var decision = await authorizer.AuthorizeAsync(ConfigurationPermissions.Purge);
        if (!decision.IsAllowed) return decision.ToFailure();

        try { await operation(); return Result.Success(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return Result.Failure(FailureMessage(exception), ErrorStatus(exception)); }
    }

    private string FailureMessage(Exception exception)
    {
        services.GetService<ILogger<ConfigurationFacade>>()?.LogError(exception, "Configuration operation failed.");
        return ErrorStatus(exception) switch
        {
            ResultStatus.Conflict => "Configuration changed. Refresh before retrying.",
            ResultStatus.NotFound => "The requested configuration entry was not found.",
            ResultStatus.BadRequest => "The configuration request was rejected.",
            _ => "Configuration operation failed."
        };
    }

    private static ResultStatus ErrorStatus(Exception exception) => exception switch
    {
        ConfigurationConcurrencyConflictException => ResultStatus.Conflict,
        KeyNotFoundException => ResultStatus.NotFound,
        ConfigurationValidationFailedException or ArgumentException or InvalidOperationException => ResultStatus.BadRequest,
        _ => ResultStatus.InternalError
    };
    private static ConfigurationDefinitionSummary ToSummary(ConfigurationDefinition definition)
    {
        return new ConfigurationDefinitionSummary
        {
            Kind = definition.Kind,
            DefinitionKey = definition.DefinitionKey,
            SectionPath = definition.SectionPath,
            DisplayName = definition.DisplayName,
            Description = definition.Description,
            ClrTypeName = definition.ClrTypeName,
            FromProject = definition.FromProject,
            Category = definition.Category,
            SchemaVersion = definition.SchemaVersion,
            DefinitionRevision = definition.DefinitionRevision,
            SchemaHash = definition.SchemaHash,
            Origin = definition.Origin,
            LifecycleState = ConfigurationDefinitionLifecycleState.Active
        };
    }

    private static ConfigurationDefinitionMetadataDiagnostic? PublicDiagnostic(ConfigurationDefinitionMetadataDiagnostic? diagnostic)
        => diagnostic is null ? null : diagnostic with { Message = diagnostic.Kind.ToString() };

    private static ConfigurationDefinitionSummary ToSummary(ConfigurationDefinitionCatalogEntry entry)
    {
        if (entry.Diagnostic is not null && entry.PublishedMetadata is not null)
        {
            return ToDiagnosticSummary(entry);
        }

        if (entry.Definition is { } definition)
        {
            return ToSummary(definition) with
            {
                Availability = entry.Availability,
                MetadataDiagnostic = PublicDiagnostic(entry.Diagnostic),
                LifecycleState = entry.LifecycleState
            };
        }

        var metadata = entry.PublishedMetadata
                       ?? throw new InvalidOperationException("Unavailable catalog entry has no persisted metadata envelope.");
        return new ConfigurationDefinitionSummary
        {
            DefinitionKey = metadata.DefinitionKey,
            SectionPath = metadata.SectionPath,
            DisplayName = string.IsNullOrWhiteSpace(metadata.DisplayName)
                ? metadata.DefinitionKey
                : metadata.DisplayName,
            Description = metadata.Description,
            ClrTypeName = metadata.ClrTypeName,
            FromProject = metadata.FromProject,
            Category = metadata.Category,
            SchemaVersion = metadata.SchemaVersion,
            DefinitionRevision = metadata.DefinitionRevision,
            SchemaHash = metadata.SchemaHash,
            Origin = ConfigurationDefinitionOrigin.PublishedMetadata,
            Availability = entry.Availability,
            MetadataDiagnostic = PublicDiagnostic(entry.Diagnostic),
            LifecycleState = entry.LifecycleState
        };
    }

    private static ConfigurationDefinitionSummary ToDiagnosticSummary(ConfigurationDefinitionCatalogEntry entry)
    {
        var metadata = entry.PublishedMetadata!;
        var local = entry.Definition;
        var definitionKey = FirstNonEmpty(metadata.DefinitionKey, local?.DefinitionKey);
        return new ConfigurationDefinitionSummary
        {
            DefinitionKey = definitionKey,
            SectionPath = FirstNonEmpty(metadata.SectionPath, local?.SectionPath),
            DisplayName = FirstNonEmpty(metadata.DisplayName, local?.DisplayName, definitionKey),
            Description = metadata.Description ?? local?.Description,
            ClrTypeName = FirstNonEmpty(metadata.ClrTypeName, local?.ClrTypeName),
            FromProject = FirstNonEmpty(metadata.FromProject, local?.FromProject),
            Category = metadata.Category ?? local?.Category,
            SchemaVersion = metadata.SchemaVersion,
            DefinitionRevision = metadata.DefinitionRevision,
            SchemaHash = metadata.SchemaHash,
            Origin = ConfigurationDefinitionOrigin.PublishedMetadata,
            Availability = entry.Availability,
            MetadataDiagnostic = PublicDiagnostic(entry.Diagnostic),
            LifecycleState = entry.LifecycleState
        };
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
    }

    /// <summary>Captures debug values with the actual winning provider and local definition identity.</summary>
    /// <remarks>Contains raw host data for deliberate operator inspection. Mask credentials before rendering,
    /// indexing or copying. A host without a configuration root cannot report per-value provenance.</remarks>
    public async Task<Result<IReadOnlyList<ConfigurationDebugEntry>>> GetDebugEntriesAsync()
    {
        var decision = await authorizer.AuthorizeAsync(ConfigurationPermissions.ViewSensitive);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<ConfigurationDebugEntry>>();

        try
        {
            var entries = new List<ConfigurationDebugEntry>();
            var definitions = definitionRegistry.GetAll().OrderByDescending(d => d.SectionPath.Length).ToArray();
            void Capture(string path, string? value, ConfigurationSourceDescriptor? source)
            {
                var matches = definitions.Where(d => d.SectionPath.Length == 0 ||
                    path.Equals(d.SectionPath, StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(d.SectionPath + ":", StringComparison.OrdinalIgnoreCase)).ToArray();
                entries.Add(new(path, value, source, matches.FirstOrDefault()?.DefinitionKey,
                    matches.Any(d => d.IsSensitiveConfigurationPath(path))));
            }

            if (runtimeContext.Root is { } root)
            {
                var providers = root.Providers.ToArray();
                var sources = sourceInspector.GetSources().ToDictionary(s => s.PriorityIndex);
                root.GetDebugView(context =>
                {
                    var index = Array.LastIndexOf(providers, context.ConfigurationProvider);
                    Capture(context.Path, context.Value, sources.GetValueOrDefault(index));
                    return string.Empty;
                });
            }
            else
            {
                foreach (var item in runtimeContext.Configuration.AsEnumerable().OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                    if (item.Value is not null) Capture(item.Key, item.Value, null);
            }

            return Result.Success<IReadOnlyList<ConfigurationDebugEntry>>(entries);
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<ConfigurationDebugEntry>>(FailureMessage(ex), ErrorStatus(ex));
        }
    }

}
