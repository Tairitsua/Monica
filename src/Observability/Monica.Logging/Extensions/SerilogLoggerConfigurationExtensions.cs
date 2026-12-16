using Monica.Logging.Providers.Serilog.Support;
using Serilog;
using Serilog.Configuration;

namespace Monica.Logging.Extensions;

/// <summary>
/// Extends Serilog configuration with Monica-specific enrichers.
/// </summary>
public static class SerilogLoggerConfigurationExtensions
{
    /// <summary>
    /// Enriches log events with the current managed thread id.
    /// </summary>
    public static LoggerConfiguration WithThreadId(this LoggerEnrichmentConfiguration enrichmentConfiguration)
    {
        ArgumentNullException.ThrowIfNull(enrichmentConfiguration);
        return enrichmentConfiguration.With<ThreadIdEnricher>();
    }

    /// <summary>
    /// Enriches log events with the current thread name when available.
    /// </summary>
    public static LoggerConfiguration WithThreadName(this LoggerEnrichmentConfiguration enrichmentConfiguration)
    {
        ArgumentNullException.ThrowIfNull(enrichmentConfiguration);
        return enrichmentConfiguration.With<ThreadNameEnricher>();
    }
}
