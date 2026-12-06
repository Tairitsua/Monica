using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

namespace Monica.Testing.Hosting;

/// <summary>
/// Keeps hosts created for tests from writing to the Windows event log.
/// </summary>
public static class TestHostLoggingExtensions
{
    /// <summary>
    /// Removes the Windows EventLog logger provider that the default host builders register.
    /// </summary>
    /// <param name="logging">The logging builder of a host created for a test.</param>
    /// <returns>The same logging builder for chaining.</returns>
    /// <remarks>
    /// <para>
    /// Host application builders created with default services register console, debug, event source and,
    /// on Windows, EventLog logging. The EventLog provider writes synchronously and sends every warning and
    /// above to the machine's Application log, so a test suite that exercises failure paths displaces the
    /// entries that follow a real crash. This method removes only that provider registration. Console, debug,
    /// event source and test-registered providers keep logging.
    /// </para>
    /// <para>
    /// Call it right after the builder is created and before the host is built. It has no effect where the
    /// provider is not registered, such as on other platforms.
    /// </para>
    /// </remarks>
    public static ILoggingBuilder RemoveEventLogProvider(this ILoggingBuilder logging)
    {
        var services = logging.Services;
        for (var index = services.Count - 1; index >= 0; index--)
        {
            var descriptor = services[index];
            if (descriptor.ServiceType == typeof(ILoggerProvider)
                && descriptor.ImplementationType == typeof(EventLogLoggerProvider))
            {
                services.RemoveAt(index);
            }
        }

        return logging;
    }
}
