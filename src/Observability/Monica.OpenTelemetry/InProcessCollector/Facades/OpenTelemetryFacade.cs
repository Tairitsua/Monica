using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Monica.Core.Extensions;
using Monica.Core.Results;
using Monica.OpenTelemetry.InProcessCollector.Models;
using Monica.OpenTelemetry.InProcessCollector.Services;
using Monica.OpenTelemetry.Localization;

namespace Monica.OpenTelemetry.InProcessCollector.Facades;

/// <summary>
/// Host-facing entry point for OpenTelemetry in-process metric snapshots.
/// </summary>
/// <remarks>Resolve in the caller's scope when the in-process collector is enabled.</remarks>
public sealed class OpenTelemetryFacade
{
    private readonly IPermissionAuthorizer _authorizer;
    private readonly InProcessMetricsCollector _collector;
    private readonly ILogger<OpenTelemetryFacade> _logger;
    private readonly IStringLocalizer<OpenTelemetryResource> _localizer;

    internal OpenTelemetryFacade(
        IPermissionAuthorizer authorizer,
        InProcessMetricsCollector collector,
        ILogger<OpenTelemetryFacade> logger,
        IStringLocalizer<OpenTelemetryResource> localizer)
    {
        _authorizer = authorizer;
        _collector = collector;
        _logger = logger;
        _localizer = localizer;
    }

    /// <summary>
    /// Gets the full read-only snapshot, including all retained history, for the current instance.
    /// </summary>
    public Task<Result<OpenTelemetrySnapshot>> GetSnapshotAsync() => ReadSnapshotAsync(_collector.GetSnapshot);

    /// <summary>
    /// Gets a read-only instrument and series summary. Only an exact instrument and series selection includes
    /// history and histogram statistics. A null series key requests summaries alone. An empty key selects
    /// the untagged series.
    /// </summary>
    /// <param name="instrumentId">The collector-local instrument identity, or null for summaries alone.</param>
    /// <param name="seriesKey">The exact normalized series key within that instrument.</param>
    public Task<Result<OpenTelemetrySnapshot>> GetDashboardSnapshotAsync(string? instrumentId, string? seriesKey) =>
        ReadSnapshotAsync(() => _collector.GetDashboardSnapshot(instrumentId, seriesKey));

    private async Task<Result<OpenTelemetrySnapshot>> ReadSnapshotAsync(Func<OpenTelemetrySnapshot> read)
    {
        var decision = await _authorizer.AuthorizeAsync(OpenTelemetryPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<OpenTelemetrySnapshot>();

        try
        {
            return Result.Success(read());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read OpenTelemetry in-process metrics snapshot.");
            return Result.Failure<OpenTelemetrySnapshot>(
                _localizer["Snapshot:ReadFailed"],
                ResultStatus.InternalError);
        }
    }
}
