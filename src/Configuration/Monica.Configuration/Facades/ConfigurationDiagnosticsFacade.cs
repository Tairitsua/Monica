using Monica.Core.Skills.Annotations;
using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Abstractions.Internal;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using Monica.Core;
using Monica.Core.Configuration;
using Monica.Core.Results;

namespace Monica.Configuration.Facades;

/// <summary>Inspects source precedence, runtime status and explicitly authorized maintenance operations.</summary>
[SkillSource("configuration")]
public sealed class ConfigurationDiagnosticsFacade
{
    private readonly ConfigurationFacade access;
    private readonly IConfigurationDefinitionRegistry definitionRegistry;
    private readonly IConfigurationStore? store;
    private readonly ConfigurationRuntimeContext runtimeContext;
    private readonly IConfigurationSourceInspector sourceInspector;
    private readonly IPermissionAuthorizer authorizer;
    private readonly IConfigurationReloadBroadcastService? broadcast;
    private readonly IEnumerable<IConfigurationChangeNotifier> notifierServices;
    private readonly MonicaApplication application;
    private readonly ConfigurationRuntimeValidationService validation;
    private readonly IConfigurationRuntimeReloadService reload;
    private readonly IConfigurationStoreStateTracker tracker;

    internal ConfigurationDiagnosticsFacade(ConfigurationFacade access,
        IConfigurationDefinitionRegistry definitionRegistry,
        IConfigurationStore? store,
        ConfigurationRuntimeContext runtimeContext,
        IConfigurationSourceInspector sourceInspector,
        IPermissionAuthorizer authorizer,
        IConfigurationReloadBroadcastService? broadcast,
        IEnumerable<IConfigurationChangeNotifier> notifierServices,
        MonicaApplication application,
        ConfigurationRuntimeValidationService validation,
        IConfigurationRuntimeReloadService reload,
        IConfigurationStoreStateTracker tracker)
    {
        this.access = access;
        this.definitionRegistry = definitionRegistry;
        this.store = store;
        this.runtimeContext = runtimeContext;
        this.sourceInspector = sourceInspector;
        this.authorizer = authorizer;
        this.broadcast = broadcast;
        this.notifierServices = notifierServices;
        this.application = application;
        this.validation = validation;
        this.reload = reload;
        this.tracker = tracker;
    }

    private IConfigurationStore Store => store ?? throw new InvalidOperationException("Maintenance requires a Managed store.");
    public bool HasManagedStore => store is not null;
    public string? MaintenanceReadOnlyReason => runtimeContext.MaintenanceReadOnlyReason;

    /// <summary>Reads the frozen Core debug-policy state without accessing a store.</summary>
    public Task<Result<ApplicationDebugModeState>> GetDebugModeStateAsync(CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => Task.FromResult(application.GetDebugModeState()), ct: cancellationToken);

    public Task<Result<ConfigurationValidationReport>> GetRuntimeValidationReportAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return access.ReadAsync(() => Task.FromResult(validation.GetReport()),
            redact: ConfigurationReadProjection.Report, ct: cancellationToken);
    }

    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<ConfigurationReloadStatusReport>> GetRuntimeReloadStatusAsync(CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => reload.GetStatusAsync(cancellationToken),
            redact: ConfigurationReadProjection.Reload, ct: cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.Reload)]
    public Task<Result<ConfigurationReloadStatusReport>> ReloadRuntimeConfigurationAsync(CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => reload.ReloadAsync(cancellationToken),
            ConfigurationPermissions.Reload, redact: ConfigurationReadProjection.Reload, ct: cancellationToken);

    public Task<Result<ConfigurationReloadBroadcastResult>> BroadcastReloadAllAsync(CancellationToken cancellationToken = default) =>
        access.ReadAsync(async () =>
        {
            var result = await (broadcast ?? throw new InvalidOperationException("Broadcast requires a Managed store.")).BroadcastAllAsync(cancellationToken);
            return result with { PostCommitIssues = ConfigurationReadProjection.PostCommit(result.PostCommitIssues) };
        }, ConfigurationPermissions.Reload, ct: cancellationToken);

    public Task<Result<ConfigurationStorageOverview>> GetStorageOverviewAsync(CancellationToken cancellationToken = default) => access.ReadAsync(() =>
    {
        var notifiers = notifierServices.Select(notifier =>
            new ConfigurationNotifierDescriptor(notifier.GetType().Name, notifier.Channel)).ToArray();
        return Task.FromResult(new ConfigurationStorageOverview
        {
            Store = Store.Descriptor,
            SupportsSnapshots = Store is IConfigurationSnapshotStore,
            HasChangeNotifier = notifiers.Length > 0,
            Notifiers = notifiers
        });
    }, ct: cancellationToken);

    /// <summary>Lists keys unknown to this host. Other hosts may still own them.</summary>
    public Task<Result<IReadOnlyDictionary<string, long>>> GetUnregisteredDocumentsAsync(CancellationToken cancellationToken = default) =>
        access.ReadAsync<IReadOnlyDictionary<string, long>>(async () =>
            (await Store.GetVersionsAsync(cancellationToken)).Where(item => !definitionRegistry.TryGet(item.Key, out _))
                .ToDictionary(StringComparer.OrdinalIgnoreCase), ct: cancellationToken);

    /// <summary>Only for keys permanently retired on all hosts. Never reuse a purged key.</summary>
    public Task<Result> PurgeDefinitionAsync(ConfigurationDefinitionPurgeRequest request, CancellationToken cancellationToken = default) =>
        access.WriteAsync(() =>
        {
            if (MaintenanceReadOnlyReason is { } reason) throw new InvalidOperationException(reason);
            if (definitionRegistry.TryGet(request.DefinitionKey, out _))
                throw new InvalidOperationException("A locally registered configuration cannot be purged.");
            return Store.PurgeDefinitionAsync(request, cancellationToken);
        }, cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<IReadOnlyList<ConfigurationStoreState>>> GetStoreStatesAsync(CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => Task.FromResult(tracker.GetStates()),
            redact: states => states.Select(state => state with { LastError = null }).ToArray(), ct: cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<IReadOnlyList<ConfigurationSourceDescriptor>>> GetConfigurationSourcesAsync(CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => Task.FromResult(sourceInspector.GetSources()),
            redact: rows => rows.Select(source => ConfigurationReadProjection.Descriptor(source)).ToArray(), ct: cancellationToken);

    public Task<Result<IReadOnlyList<ConfigurationSourceInventory>>> GetConfigurationSourceInventoriesAsync(CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => sourceInspector.GetSourceInventoriesAsync(cancellationToken),
            redact: rows => rows.Select(ConfigurationReadProjection.Inventory).ToArray(), ct: cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<IReadOnlyList<ConfigurationDefinitionSourceContribution>>> GetDefinitionSourceContributionsAsync(string definitionKey, CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => Task.FromResult(sourceInspector.GetDefinitionContributions(definitionRegistry.GetRequired(definitionKey))),
            redact: rows => rows.Select(row => row with { Source = ConfigurationReadProjection.Descriptor(row.Source) }).ToArray(), ct: cancellationToken);

    public Task<Result<ConfigurationSourceChain>> GetSourceChainAsync(string definitionKey, LogicalPath logicalPath, CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => Task.FromResult(sourceInspector.GetSourceChain(definitionRegistry.GetRequired(definitionKey), logicalPath)),
            redact: chain => ConfigurationReadProjection.Chain(chain, definitionRegistry), ct: cancellationToken);

    public Task<Result<IReadOnlyList<ConfigurationSourceChain>>> GetSourceChainsAsync(string definitionKey, IReadOnlyList<LogicalPath> logicalPaths, CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => Task.FromResult(sourceInspector.GetSourceChains(definitionRegistry.GetRequired(definitionKey), logicalPaths)),
            redact: rows => rows.Select(chain => ConfigurationReadProjection.Chain(chain, definitionRegistry)).ToArray(), ct: cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.ViewSensitive)]
    public Task<Result<ConfigurationSourceFileView>> GetSourceFileViewAsync(string sourceKey, CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => sourceInspector.GetSourceFileViewAsync(sourceKey, cancellationToken),
            ConfigurationPermissions.ViewSensitive, ct: cancellationToken);

    public Task<Result<string>> GetDebugViewAsync(CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => Task.FromResult(runtimeContext.Root?.GetDebugView() ?? string.Empty),
            ConfigurationPermissions.ViewSensitive, ct: cancellationToken);

    public async Task<Result<IReadOnlyList<ConfigurationDebugEntry>>> GetDebugEntriesAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(ConfigurationPermissions.ViewSensitive, ct: cancellationToken);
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
            return Result.Failure<IReadOnlyList<ConfigurationDebugEntry>>(access.FailureMessage(ex), ConfigurationFacade.ErrorStatus(ex));
        }
    }
}
