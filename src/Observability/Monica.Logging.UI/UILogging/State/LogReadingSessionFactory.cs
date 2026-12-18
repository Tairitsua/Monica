using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Logging.UI.UILogging.Models;
using Monica.Logging.UI.UILogging.Support;
using Monica.Modules;

namespace Monica.Logging.UI.UILogging.State;

/// <summary>
/// Creates independent local log readers using the configuration and file catalog registered by AddLoggingUI.
/// The factory shares no cursor, buffer or subscriptions between readers.
/// </summary>
public sealed class LogReadingSessionFactory(
    IOptions<ModuleLoggingOption> loggingOptions,
    IOptions<ModuleLoggingUIOption> uiOptions,
    LogFileQueryService files,
    ILogger<LogReadingSession> logger)
{
    /// <summary>
    /// Creates a paused reader. The caller must asynchronously dispose it before the host shuts down.
    /// The built-in monitor and catalog borrow their reader from <see cref="LoggingWorkspaceSession"/>.
    /// </summary>
    public LogReadingSession Create() => new(
        new ScreenLogBuffer(uiOptions), new LogTailService(loggingOptions, uiOptions, logger), files, logger);
}
