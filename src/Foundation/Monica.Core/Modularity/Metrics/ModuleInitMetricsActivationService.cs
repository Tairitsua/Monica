using Microsoft.Extensions.Hosting;
using Monica.Core;
using Monica.Core.Modularity.Diagnostics.Services;

namespace Monica.Core.Modularity.Metrics;

/// <summary>Publishes completed registration and the optional application readiness measurement.</summary>
internal sealed class ModuleInitMetricsActivationService(
    ModuleInitMetrics metrics,
    ModuleDiagnosticsService diagnostics,
    MonicaApplication application) : BackgroundService
{
    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await base.StopAsync(cancellationToken);
        }
        finally
        {
            // .NET 10 schedules all of ExecuteAsync on the thread pool, so an immediate shutdown can begin before
            // the worker's first observation. StopAsync is the host-owned synchronization point that guarantees the
            // readiness revision is published; ModuleInitMetrics suppresses a duplicate if the worker won the race.
            metrics.Observe(diagnostics.GetSnapshot());
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var snapshot = diagnostics.GetSnapshot();
        metrics.Observe(snapshot);
        if (application.StartupTiming is not null && snapshot.Summary.ApplicationStartupDurationMs is null)
        {
            await application.Profiling.WaitForApplicationReadyAsync(stoppingToken);
            metrics.Observe(diagnostics.GetSnapshot());
        }
    }
}
