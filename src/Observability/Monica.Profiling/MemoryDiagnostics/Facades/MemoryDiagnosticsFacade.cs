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
    private readonly MemoryDiagnosticsService _service;
    private readonly ILogger<MemoryDiagnosticsFacade> _logger;

    internal MemoryDiagnosticsFacade(MemoryDiagnosticsService service, ILogger<MemoryDiagnosticsFacade> logger)
    {
        _service = service;
        _logger = logger;
    }

    /// <summary>
    /// Captures process memory and the latest completed GC without inducing a collection.
    /// </summary>
    public Result<MemorySnapshot> GetCurrentSnapshot()
    {
        try
        {
            return Result.Success(_service.CaptureSnapshot());
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Failed to capture the current memory snapshot.");
            return Result.Failure<MemorySnapshot>(exception.GetMessageRecursively(), ResultStatus.InternalError);
        }
    }
}
