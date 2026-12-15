using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.Core.Extensions;
using Monica.Core.Results;
using Monica.Profiling.ExecutionTiming.Models;
using Monica.Profiling.ExecutionTiming.Services;

namespace Monica.Profiling.ExecutionTiming.Facades;

/// <summary>
/// Provides result-envelope entry points for execution-timing diagnostics used by APIs and UI pages.
/// </summary>
public sealed class ExecutionTimingFacade
{
    private readonly IPermissionAuthorizer _authorizer;
    private readonly ExecutionTimingService _executionTimingService;
    private readonly ILogger<ExecutionTimingFacade> _logger;

    internal ExecutionTimingFacade(
        IPermissionAuthorizer authorizer,
        ExecutionTimingService executionTimingService,
        ILogger<ExecutionTimingFacade> logger)
    {
        _authorizer = authorizer;
        _executionTimingService = executionTimingService;
        _logger = logger;
    }

    public async Task<Result<IReadOnlyList<ExecutionTimingStatistics>>> GetStatisticsAsync()
    {
        var decision = await _authorizer.AuthorizeAsync(ExecutionTimingPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<ExecutionTimingStatistics>>();

        try
        {
            return Result.Success(_executionTimingService.GetStatistics());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load execution timing statistics.");
            return Result.Failure<IReadOnlyList<ExecutionTimingStatistics>>("Failed to load execution timing statistics.");
        }
    }

    public async Task<Result<IReadOnlyList<RunningExecutionTimingInfo>>> GetRunningOperationsAsync()
    {
        var decision = await _authorizer.AuthorizeAsync(ExecutionTimingPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<RunningExecutionTimingInfo>>();

        try
        {
            return Result.Success(_executionTimingService.GetRunningOperations());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load running execution timing operations.");
            return Result.Failure<IReadOnlyList<RunningExecutionTimingInfo>>("Failed to load running execution timing operations.");
        }
    }
}
