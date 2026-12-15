using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.Core.Extensions;
using Monica.Core.Results;
using Monica.Profiling.MemoryDiagnostics.Models;
using Monica.Profiling.MemoryDiagnostics.Services;

namespace Monica.Profiling.MemoryDiagnostics.Facades;

/// <summary>
/// Scoped entry point for reading current-process memory and GC diagnostics.
/// </summary>
public sealed class MemoryDiagnosticsFacade
{
    private readonly IPermissionAuthorizer _authorizer;
    private readonly MemoryDiagnosticsService _service;
    private readonly ILogger<MemoryDiagnosticsFacade> _logger;

    internal MemoryDiagnosticsFacade(
        IPermissionAuthorizer authorizer,
        MemoryDiagnosticsService service, ILogger<MemoryDiagnosticsFacade> logger)
    {
        _authorizer = authorizer;
        _service = service;
        _logger = logger;
    }

    /// <summary>
    /// Captures process memory and the latest completed GC without inducing a collection.
    /// </summary>
    public async Task<Result<MemorySnapshot>> GetCurrentSnapshotAsync()
    {
        var decision = await _authorizer.AuthorizeAsync(MemoryAnalysisPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<MemorySnapshot>();

        try
        {
            return Result.Success(_service.CaptureSnapshot());
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Failed to capture the current memory snapshot.");
            return Result.Failure<MemorySnapshot>("Failed to read process memory statistics.", ResultStatus.InternalError);
        }
    }
}
