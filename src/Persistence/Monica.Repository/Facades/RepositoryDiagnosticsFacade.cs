using Microsoft.Extensions.Logging;
using Monica.Core.Authorization;
using Monica.Modules;
using Monica.Core.Extensions;
using Monica.Core.Results;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.Persistence.Models;

namespace Monica.Repository.Facades;

/// <summary>
/// UI-facing Repository diagnostics entry point.
/// </summary>
public sealed class RepositoryDiagnosticsFacade(
    IPermissionAuthorizer authorizer,
    ILogger<RepositoryDiagnosticsFacade> logger,
    IRepositoryDbContextDiagnosticsService diagnosticsService)
{
    /// <summary>
    /// Gets runtime snapshots for all registered Repository DbContexts.
    /// </summary>
    /// <param name="revealConnectionStrings">Whether to include full connection strings.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Registered DbContext snapshots.</returns>
    public async Task<Result<IReadOnlyList<RepositoryDbContextSnapshot>>> GetRegisteredContextsAsync(
        bool revealConnectionStrings = false,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(RepositoryPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<RepositoryDbContextSnapshot>>();

        try
        {
            return Result.Success(await diagnosticsService.GetRegisteredContextsAsync(revealConnectionStrings, cancellationToken));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Repository diagnostics operation failed.");
            return Result.Failure<IReadOnlyList<RepositoryDbContextSnapshot>>("Failed to load Repository DbContext diagnostics.");
        }
    }

    /// <summary>
    /// Gets activity rows for one registered Repository DbContext.
    /// </summary>
    /// <param name="contextId">Selected DbContext identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Activity result.</returns>
    public async Task<Result<RepositoryActivityResult>> GetActivityAsync(
        string contextId,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(RepositoryPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<RepositoryActivityResult>();

        try
        {
            return Result.Success(await diagnosticsService.GetActivityAsync(contextId, cancellationToken));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Repository diagnostics operation failed.");
            return Result.Failure<RepositoryActivityResult>("Failed to load Repository activity diagnostics.");
        }
    }

    /// <summary>
    /// Gets migration status for one registered Repository DbContext.
    /// </summary>
    /// <param name="contextId">Selected DbContext identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Migration status.</returns>
    public async Task<Result<RepositoryMigrationStatus>> GetMigrationStatusAsync(
        string contextId,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(RepositoryPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<RepositoryMigrationStatus>();

        try
        {
            return Result.Success(await diagnosticsService.GetMigrationStatusAsync(contextId, cancellationToken));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Repository diagnostics operation failed.");
            return Result.Failure<RepositoryMigrationStatus>("Failed to load Repository migration status.");
        }
    }

    /// <summary>
    /// Applies pending migrations for one registered Repository DbContext.
    /// </summary>
    /// <param name="contextId">Selected DbContext identifier.</param>
    /// <param name="commandTimeout">Migration command timeout.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Migration update result.</returns>
    public async Task<Result<RepositoryMigrationUpdateResult>> UpdateMigrationAsync(
        string contextId,
        TimeSpan commandTimeout,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(RepositoryPermissions.Migrate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<RepositoryMigrationUpdateResult>();

        try
        {
            return Result.Success(await diagnosticsService.UpdateMigrationAsync(contextId, commandTimeout, cancellationToken));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Repository diagnostics operation failed.");
            return Result.Failure<RepositoryMigrationUpdateResult>("Failed to update Repository migrations.");
        }
    }

    /// <summary>
    /// Applies pending migrations for all registered Repository DbContexts.
    /// </summary>
    /// <param name="commandTimeout">Migration command timeout.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Per-context update results.</returns>
    public async Task<Result<IReadOnlyList<RepositoryMigrationUpdateResult>>> UpdateAllPendingMigrationsAsync(
        TimeSpan commandTimeout,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(RepositoryPermissions.Migrate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<RepositoryMigrationUpdateResult>>();

        try
        {
            return Result.Success(await diagnosticsService.UpdateAllPendingMigrationsAsync(commandTimeout, cancellationToken));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Repository diagnostics operation failed.");
            return Result.Failure<IReadOnlyList<RepositoryMigrationUpdateResult>>("Failed to update Repository migrations.");
        }
    }
}
