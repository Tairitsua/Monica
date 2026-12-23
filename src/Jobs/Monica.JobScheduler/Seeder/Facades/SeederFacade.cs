using Monica.JobScheduler.Seeder.Services.Support;
using Monica.Core.Authorization;
using Monica.Core.ApplicationRoles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Results;
using Monica.JobScheduler.Seeder.Abstractions;
using Monica.JobScheduler.Seeder.Models;
using Monica.Modules;

namespace Monica.JobScheduler.Seeder.Facades;

/// <summary>
/// Exposes sanitized, current-process Seeder diagnostics to host and UI consumers.
/// </summary>
public sealed class SeederFacade(
    IPermissionAuthorizer authorizer,
    ISeederState state,
    IOptions<ModuleSeederOption> options,
    ILogger<SeederFacade> logger,
    ISeederExecutor executor)
{
    /// <summary>
    /// Explicitly runs one discovered seeder and its unsatisfied eligible prerequisites through the native executor.
    /// This can mutate external resources. Disabled dependencies, unknown identities, and overlapping batches are
    /// rejected before execution. A required automatic seeder gates readiness until its first successful run.
    /// </summary>
    public async Task<Result<SeederStateSnapshot>> RunAsync(string seederTypeName, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(SeederPermissions.Execute, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<SeederStateSnapshot>();

        try
        {
            return Result.Success(await executor.RunAsync(seederTypeName, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RoleUnavailableException ex)
        {
            return Result.Failure<SeederStateSnapshot>(ex.Message, ResultStatus.ServiceUnavailable);
        }
        catch (SeederAdmissionException ex)
        {
            return Result.Failure<SeederStateSnapshot>(ex.Message, ResultStatus.Conflict);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to execute Seeder {SeederTypeName}.", seederTypeName);
            return Result.Failure<SeederStateSnapshot>("Failed to execute Seeder.");
        }
    }

    /// <summary>
    /// Captures the effective module configuration and current host-owned Seeder run.
    /// </summary>
    /// <param name="cancellationToken">Cancels snapshot capture before it begins.</param>
    /// <returns>A successful result containing the diagnostics snapshot, or a failure result when capture fails.</returns>
    public async Task<Result<SeederDiagnosticsSnapshot>> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(SeederPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<SeederDiagnosticsSnapshot>();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var configured = options.Value;
            var snapshot = new SeederDiagnosticsSnapshot
            {
                Configuration = new SeederConfigurationSnapshot
                {
                    MaxConcurrency = configured.MaxConcurrency,
                    DefaultExecutionMode = configured.DefaultExecutionMode,
                    DefaultCriticality = configured.DefaultCriticality,
                    DefaultMaxAttempts = configured.DefaultMaxAttempts,
                    RetryBaseDelay = configured.RetryBaseDelay,
                    RetryMaxDelay = configured.RetryMaxDelay,
                    DefaultFailureBehavior = configured.DefaultFailureBehavior
                },
                Run = state.GetSnapshot()
            };
            return Result.Success(snapshot);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to capture Seeder diagnostics.");
            return Result.Failure<SeederDiagnosticsSnapshot>("Failed to capture Seeder diagnostics.");
        }
    }
}
