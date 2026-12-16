using Monica.Logging.Providers.Serilog.Support;
using Serilog;
using Serilog.Configuration;
using Serilog.Events;

namespace Monica.Logging.Extensions;

/// <summary>
/// Extends Serilog filter configuration with Monica-specific helpers.
/// </summary>
public static class SerilogLoggerFilterExtensions
{
    /// <summary>
    /// Filters duplicate rendered messages for Serilog sinks only, in a fixed window from their first emission.
    /// Other host providers, including OpenTelemetry, receive their events independently.
    /// </summary>
    /// <remarks>
    /// Only events matching <paramref name="inclusionPredicate"/> are tracked. At the 16,384 active-message
    /// limit, new messages pass through without tracking until existing windows expire.
    /// </remarks>
    public static LoggerConfiguration UniqueOverSpan(
        this LoggerFilterConfiguration configuration,
        Func<LogEvent, bool> inclusionPredicate,
        TimeSpan span)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(inclusionPredicate);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(span, TimeSpan.Zero);
        return configuration.With(new UniqueOverSpanFilter(inclusionPredicate, span));
    }
}
