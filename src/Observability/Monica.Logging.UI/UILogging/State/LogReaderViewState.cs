using Monica.Logging.UI.UILogging.Models;
using Monica.Logging.UI.UILogging.Support;

namespace Monica.Logging.UI.UILogging.State;

/// <summary>Immutable, circuit-local handoff between the built-in reader and file catalog.</summary>
internal sealed record LogReaderViewState(
    string? Keyword,
    LogSeverity? Severity,
    bool OnlyMatches,
    bool AutoScroll,
    int LineLimit,
    ContextLogResult? Context,
    long ContextVersion,
    LogViewerPosition? Position,
    LogViewerPosition? LivePosition);
