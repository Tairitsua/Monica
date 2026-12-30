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

/// <summary>Reads the immutable change log and restores reviewed changes in the caller scope.</summary>
[SkillSource("configuration")]
public sealed class ConfigurationHistoryFacade
{
    private readonly ConfigurationFacade access;
    private readonly IConfigurationDefinitionRegistry definitionRegistry;
    private readonly IConfigurationStore? store;
    private readonly ConfigurationRollbackService? rollback;

    internal ConfigurationHistoryFacade(ConfigurationFacade access,
        IConfigurationDefinitionRegistry definitionRegistry,
        IConfigurationStore? store,
        ConfigurationRollbackService? rollback)
    {
        this.access = access;
        this.definitionRegistry = definitionRegistry;
        this.store = store;
        this.rollback = rollback;
    }

    private IConfigurationStore Store => store ?? throw new InvalidOperationException("History requires a Managed store.");
    private ConfigurationRollbackService Rollback => rollback ?? throw new InvalidOperationException("Rollback requires a Managed store.");

    public Task<Result<IReadOnlyList<ConfigurationValueHistory>>> GetHistoryAsync(string definitionKey, LogicalPath logicalPath, CancellationToken cancellationToken = default) =>
        access.ReadAsync(async () =>
        {
            if (definitionRegistry.TryGet(definitionKey, out var definition) && definition!.Kind == ConfigurationKind.Startup)
                throw new InvalidOperationException("Startup configuration has no managed value history. Use the global audit query.");
            return await Store.QueryHistoryAsync(null, null, definitionKey, logicalPath, null, cancellationToken);
        }, redact: rows => rows.Select(row => ConfigurationReadProjection.History(row, definitionRegistry)).ToArray(), ct: cancellationToken);

    public Task<Result<IReadOnlyList<ConfigurationValueHistory>>> QueryHistoryAsync(DateTimeOffset? from = null, DateTimeOffset? to = null,
        string? definitionKey = null, LogicalPath? logicalPath = null, string? mutationGroupId = null, CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => Store.QueryHistoryAsync(from, to, definitionKey, logicalPath, mutationGroupId, cancellationToken),
            redact: rows => rows.Select(row => ConfigurationReadProjection.History(row, definitionRegistry)).ToArray(), ct: cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<ConfigurationHistoryPageResult>> QueryHistoryPageAsync(ConfigurationHistoryPageRequest request,
        CancellationToken cancellationToken = default) => access.ReadAsync(() => Store.QueryHistoryPageAsync(request, cancellationToken),
            redact: page => page with { Items = page.Items.Select(row => ConfigurationReadProjection.History(row, definitionRegistry)).ToArray() }, ct: cancellationToken);

    /// <summary>Gets one value-history record by its identifier.</summary>
    public Task<Result<ConfigurationValueHistory>> GetHistoryByIdAsync(string historyId, CancellationToken cancellationToken = default) =>
        access.ReadAsync(async () => await Store.GetHistoryByIdAsync(historyId, cancellationToken)
            ?? throw new KeyNotFoundException($"Configuration history '{historyId}' was not found."),
            redact: row => ConfigurationReadProjection.History(row, definitionRegistry), ct: cancellationToken);

    public Task<Result<IReadOnlyList<ConfigurationMutationGroup>>> GetMutationGroupsAsync(DateTimeOffset? from = null, DateTimeOffset? to = null,
        string? definitionKey = null, CancellationToken cancellationToken = default) => access.ReadAsync(() => Store.ListGroupsAsync(from, to, definitionKey, cancellationToken), ct: cancellationToken);

    public Task<Result<ConfigurationMutationGroupPageResult>> QueryMutationGroupsPageAsync(ConfigurationMutationGroupPageRequest request,
        CancellationToken cancellationToken = default) => access.ReadAsync(() => Store.QueryGroupsPageAsync(request, cancellationToken),
            ct: cancellationToken);

    public Task<Result<ConfigurationMutationGroup>> GetMutationGroupAsync(string groupId, CancellationToken cancellationToken = default) => access.ReadAsync(async () =>
        await Store.GetGroupAsync(groupId, cancellationToken) ?? throw new KeyNotFoundException($"Mutation group '{groupId}' was not found."), ct: cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<IReadOnlyList<ConfigurationValueHistory>>> GetGroupHistoryAsync(string groupId, CancellationToken cancellationToken = default) =>
        QueryHistoryAsync(mutationGroupId: groupId, cancellationToken: cancellationToken);

    public Task<Result<ConfigurationHistoryRollbackPreview>> PreviewHistoryRollbackAsync(
        IReadOnlyList<string> historyIds, CancellationToken cancellationToken = default) =>
        access.ReadAsync(() => Rollback.PreviewHistoriesAsync(historyIds, cancellationToken),
            ConfigurationPermissions.Edit, redact: preview => preview with { CurrentValuesByHistoryId = new Dictionary<string, ConfigurationStoredValue?>(), Issues = ConfigurationReadProjection.Issues(preview.Issues) }, ct: cancellationToken);

    /// <summary>Reverses selected entries against all document revisions returned by the preview.</summary>
    public Task<Result<ConfigurationMutationGroupApplyResult>> RollbackHistoriesAsync(IReadOnlyList<string> historyIds,
        IReadOnlyDictionary<string, long> expectedVersions, string? reason = null, CancellationToken cancellationToken = default) =>
        access.ApplyAsync(context => Rollback.RollbackHistoriesAsync(historyIds, expectedVersions, context with { Reason = reason }, cancellationToken), cancellationToken);

    /// <summary>Appends a reversal linked to the original group without modifying the original audit.</summary>
    public Task<Result<ConfigurationMutationGroupApplyResult>> RollbackGroupAsync(string groupId,
        IReadOnlyDictionary<string, long> expectedVersions, string? reason = null, CancellationToken cancellationToken = default) =>
        access.ApplyAsync(context => Rollback.RollbackGroupAsync(groupId, expectedVersions, context with { Reason = reason }, cancellationToken), cancellationToken);
}
