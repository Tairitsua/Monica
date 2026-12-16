using Monica.Core.Authorization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Core.UI.Localization;
using Monica.Core.UI.UISystemInfo.Models;
using Monica.Core.UI.UISystemInfo.Services;
using Monica.UI.Shared.Services;

namespace Monica.Core.UI.UISystemInfo.Facades;

/// <summary>
/// Provides the UI and HTTP boundary for safe, point-in-time host diagnostics and the optional self-restart action.
/// </summary>
public sealed class SystemInfoFacade
{
    private readonly IPermissionAuthorizer _authorizer;
    private readonly SystemInfoSnapshotProvider _snapshotProvider;
    private readonly SystemInfoRestartCoordinator _restartCoordinator;
    private readonly IStringLocalizer<SystemInfoResource> localizer;
    private readonly ILogger<SystemInfoFacade> _logger;

    internal SystemInfoFacade(IPermissionAuthorizer authorizer, SystemInfoSnapshotProvider snapshots,
        SystemInfoRestartCoordinator restart, IStringLocalizer<SystemInfoResource> localizer, ILogger<SystemInfoFacade> logger)
    {
        _authorizer = authorizer;
        _snapshotProvider = snapshots;
        _restartCoordinator = restart;
        this.localizer = localizer;
        _logger = logger;
    }

    /// <summary>Returns the public runtime summary without host identifiers, paths or listening addresses.</summary>
    public Task<Result<SystemInfoSnapshot>> GetSnapshotAsync() => CaptureAsync(false);

    /// <summary>Returns the full host dossier only to callers with ViewSensitive.</summary>
    public Task<Result<SystemInfoSnapshot>> GetSensitiveSnapshotAsync() => CaptureAsync(true);

    private async Task<Result<SystemInfoSnapshot>> CaptureAsync(bool sensitive)
    {
        var decision = await _authorizer.AuthorizeAsync(sensitive ? SystemInfoPermissions.ViewSensitive : SystemInfoPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<SystemInfoSnapshot>();

        try
        {
            var snapshot = _snapshotProvider.Capture();
            return Result.Success(sensitive ? snapshot : snapshot with
            {
                Process = snapshot.Process with { ProcessPath = null, ProcessId = null },
                Host = snapshot.Host with { MachineName = null, UserName = null, UserDomainName = null, CurrentDirectory = null },
                Endpoints = [],
                ApplicationModel = null,
                MonicaHost = null
            });
        }
        catch (SystemInfoUnavailableException ex)
        {
            _logger.LogWarning(ex, "System information is unavailable. Reason: {Reason}.", ex.Reason);
            var key = ex.Reason switch
            {
                SystemInfoUnavailableReason.BrowserRuntime => "Service:Errors:BrowserRuntimeUnsupported",
                SystemInfoUnavailableReason.EntryAssemblyUnavailable => "Service:Errors:EntryAssemblyUnavailable",
                _ => throw new ArgumentOutOfRangeException(nameof(ex.Reason), ex.Reason, null)
            };

            return Result.Failure<SystemInfoSnapshot>(localizer[key].Value);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to capture system information.");
            return Result.Failure<SystemInfoSnapshot>(localizer["Service:Errors:GetSystemInfoFailed"].Value);
        }
    }

    /// <summary>
    /// Requests graceful host shutdown so an external supervisor can restart the process.
    /// </summary>
    /// <returns>A localized result describing whether shutdown was scheduled.</returns>
    public async Task<Result> RequestSelfRestartAsync()
    {
        var decision = await _authorizer.AuthorizeAsync(SystemInfoPermissions.Restart);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            var request = _restartCoordinator.Request();
            return request.Status switch
            {
                SystemInfoRestartStatus.Scheduled => Result.Success().WithMessage(localizer[
                    "Service:Messages:RestartRequested",
                    request.Delay.TotalSeconds].Value),
                SystemInfoRestartStatus.Disabled => Result.Failure(localizer[
                    "Service:Errors:SelfRestartDisabled"].Value),
                SystemInfoRestartStatus.AlreadyPending => Result.Failure(localizer[
                    "Service:Errors:RestartAlreadyRequested"].Value),
                _ => throw new ArgumentOutOfRangeException(nameof(request.Status), request.Status, null)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to schedule graceful shutdown for a self restart request.");
            return Result.Failure(localizer["Service:Errors:RestartSchedulingFailed"].Value);
        }
    }
}
