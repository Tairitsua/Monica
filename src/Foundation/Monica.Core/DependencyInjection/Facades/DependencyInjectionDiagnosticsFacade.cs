using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Results;
using Monica.Core.DependencyInjection.Models;
using Monica.Core.DependencyInjection.Services;

namespace Monica.Core.DependencyInjection.Facades;

/// <summary>
/// Query-oriented facade for dependency-injection diagnostics consumers such as UI pages.
/// </summary>
public sealed class DependencyInjectionDiagnosticsFacade(
    IPermissionAuthorizer authorizer,
    IServiceProvider serviceProvider,
    ILogger<DependencyInjectionDiagnosticsFacade> logger)
{
    /// <summary>
    /// Gets the finalized dependency-injection diagnostics snapshot.
    /// </summary>
    public async Task<Result<DependencyInjectionDiagnosticsSnapshot>> GetSnapshotAsync()
    {
        var decision = await authorizer.AuthorizeAsync(DependencyInjectionPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<DependencyInjectionDiagnosticsSnapshot>();

        try
        {
            var diagnosticsService = serviceProvider.GetRequiredService<DependencyInjectionDiagnosticsService>();
            return Result.Success(diagnosticsService.GetSnapshot());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to build the dependency-injection diagnostics snapshot.");
            return Result.Failure<DependencyInjectionDiagnosticsSnapshot>(
                "Failed to build the dependency-injection diagnostics snapshot.");
        }
    }
}
