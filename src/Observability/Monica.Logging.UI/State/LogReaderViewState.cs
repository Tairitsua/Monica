using Monica.Logging.UI.Models;
using Monica.Logging.UI.Support;

namespace Monica.Logging.UI.State;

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
