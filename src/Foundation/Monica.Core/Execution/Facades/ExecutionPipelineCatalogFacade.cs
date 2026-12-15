using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.Core.Execution.Abstractions;
using Monica.Core.Execution.Models;
using Monica.Core.Results;

namespace Monica.Core.Execution.Facades;

/// <summary>
/// Provides result-envelope access to execution-pipeline catalog diagnostics for UI and host entry points.
/// </summary>
public sealed class ExecutionPipelineCatalogFacade(
    IPermissionAuthorizer authorizer,
    IExecutionPipelineCatalog catalog,
    ILogger<ExecutionPipelineCatalogFacade> logger)
{
    /// <summary>
    /// Gets all behavior registrations and observed plans for the current host.
    /// </summary>
    /// <returns>A successful immutable snapshot, or a diagnostic failure result.</returns>
    public async Task<Result<ExecutionPipelineCatalogSnapshot>> GetSnapshotAsync()
    {
        var decision = await authorizer.AuthorizeAsync(ExecutionPipelinePermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<ExecutionPipelineCatalogSnapshot>();

        try
        {
            return Result.Success(catalog.GetSnapshot());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to build the execution-pipeline catalog snapshot.");
            return Result.Failure<ExecutionPipelineCatalogSnapshot>(
                "Failed to build the execution-pipeline catalog snapshot.");
        }
    }
}
