using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Core.Extensions;
using Monica.Core.Results;
using Monica.BuildingBlocks.Models;
using Monica.BuildingBlocks.Services;

namespace Monica.BuildingBlocks.Facades;

/// <summary>
/// Host-facing facade for building-block inspection and diagnostics.
/// </summary>
public sealed class BuildingBlocksFacade(
    IPermissionAuthorizer authorizer,
    ILogger<BuildingBlocksFacade> logger,
    IServiceProvider serviceProvider)
{
    private BuildingBlockCatalogService CatalogService =>
        serviceProvider.GetRequiredService<BuildingBlockCatalogService>();

    /// <summary>
    /// Gets every discovered building block.
    /// </summary>
    /// <returns>A result envelope containing the building-block projections for the current host.</returns>
    public async Task<Result<List<BuildingBlockSummary>>> GetAllAsync()
    {
        var decision = await authorizer.AuthorizeAsync(BuildingBlocksPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<List<BuildingBlockSummary>>();

        try
        {
            return Result.Success<List<BuildingBlockSummary>>(CatalogService.GetAll());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load building blocks.");
            return Result.Failure<List<BuildingBlockSummary>>("Failed to load building blocks.");
        }
    }

    /// <summary>
    /// Gets the current host's building-block status dashboard.
    /// </summary>
    /// <returns>A result envelope containing independent coverage, topology, and catalog-health metrics.</returns>
    public async Task<Result<BuildingBlockDashboardSnapshot>> GetDashboardAsync()
    {
        var decision = await authorizer.AuthorizeAsync(BuildingBlocksPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<BuildingBlockDashboardSnapshot>();

        try
        {
            return Result.Success(CatalogService.GetDashboard());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load the building-block dashboard.");
            return Result.Failure<BuildingBlockDashboardSnapshot>("Failed to load the building-block dashboard.");
        }
    }

    /// <summary>
    /// Gets a complete typed detail projection for one building block.
    /// </summary>
    /// <param name="key">The represented CLR type's full name.</param>
    /// <param name="cancellationToken">Signals that the detail request has been cancelled.</param>
    /// <returns>A result envelope containing the detail projection.</returns>
    public async Task<Result<BuildingBlockDetail>> GetDetailAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(BuildingBlocksPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<BuildingBlockDetail>();

        try
        {
            return Result.Success(await CatalogService.GetDetailAsync(key, cancellationToken));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to resolve building block {BuildingBlockKey}.", key);
            return Result.Failure<BuildingBlockDetail>("Failed to resolve building block.");
        }
    }

    /// <summary>
    /// Gets discovered domain-event metadata.
    /// </summary>
    /// <returns>A result envelope containing domain-event metadata and representative payload structures.</returns>
    public async Task<Result<List<BuildingBlockDomainEventInfo>>> GetDomainEventsAsync()
    {
        var decision = await authorizer.AuthorizeAsync(BuildingBlocksPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<List<BuildingBlockDomainEventInfo>>();

        try
        {
            return Result.Success<List<BuildingBlockDomainEventInfo>>(CatalogService.GetDomainEvents());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load domain events.");
            return Result.Failure<List<BuildingBlockDomainEventInfo>>("Failed to load domain events.");
        }
    }

    /// <summary>
    /// Captures the names and declared descriptions of public enums from this host's discovery scope.
    /// </summary>
    /// <param name="cancellationToken">Cancels the metadata query.</param>
    /// <returns>A result containing the host identity and the complete reference in declaration order.</returns>
    /// <remarks>The query reads CLR metadata without constructing enum attributes or invoking enum code.</remarks>
    /// <exception cref="OperationCanceledException">The query was cancelled.</exception>
    public async Task<Result<EnumReferenceSnapshot>> GetEnumReferenceAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(BuildingBlocksPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<EnumReferenceSnapshot>();

        try
        {
            return Result.Success(CatalogService.GetEnumReference(cancellationToken));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to capture the enum reference.");
            return Result.Failure<EnumReferenceSnapshot>("Failed to capture the enum reference.");
        }
    }

    /// <summary>
    /// Gets enum metadata.
    /// </summary>
    /// <param name="name">An optional short enum type name used to filter the result.</param>
    /// <returns>A result envelope containing discovered enum metadata.</returns>
    public async Task<Result<List<DtoAssemblyEnumInfo>>> GetEnumInfoAsync(string? name = null)
    {
        var decision = await authorizer.AuthorizeAsync(BuildingBlocksPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<List<DtoAssemblyEnumInfo>>();

        try
        {
            return Result.Success<List<DtoAssemblyEnumInfo>>(CatalogService.GetEnumInfo(name));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load enum metadata.");
            return Result.Failure<List<DtoAssemblyEnumInfo>>("Failed to load enum metadata.");
        }
    }

}
