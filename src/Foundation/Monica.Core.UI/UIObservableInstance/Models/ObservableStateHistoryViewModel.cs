using Monica.Core.Diagnostics;
using Monica.Core.ObservableInstance.Models;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Monica.Core.UI.UIObservableInstance.Support;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Core.UI.UIObservableInstance.Models;

/// <summary>
/// UI-friendly view model for ObservableStateEntry entries
/// </summary>
public class ObservableStateHistoryViewModel
{
    #region Core Properties

    /// <summary>
    /// Timestamp when this state change occurred
    /// </summary>
    public DateTime Timestamp { get; set; }

    /// <summary>
    /// Per-instance sequence number for deterministic ordering.
    /// </summary>
    public long Sequence { get; set; }

    /// <summary>
    /// Previous state before this change
    /// </summary>
    public object? PreviousState { get; set; }

    /// <summary>
    /// Current state after this change
    /// </summary>
    public object? CurrentState { get; set; }

    /// <summary>
    /// Descriptive message about this state change
    /// </summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>
    /// Exception associated with this state change (if any)
    /// </summary>
    public ObservableExceptionSnapshot? Exception { get; set; }

    /// <summary>
    /// Log level associated with this state change (if mapped)
    /// </summary>
    public LogLevel? LogLevel { get; set; }

    #endregion

    #region Flags

    /// <summary>
    /// Whether this is an exception entry
    /// </summary>
    public bool IsException => Exception != null;

    /// <summary>
    /// Whether this is a state transition (state changed)
    /// </summary>
    public bool IsStateTransition => !Equals(PreviousState, CurrentState);

    #endregion

    #region Display Properties

    /// <summary>
    /// Formatted previous state
    /// </summary>
    public string PreviousStateDisplay => FormatStateDisplay(PreviousState);

    /// <summary>
    /// Formatted current state
    /// </summary>
    public string CurrentStateDisplay => FormatStateDisplay(CurrentState);

    /// <summary>
    /// Exception message (if exception exists)
    /// </summary>
    public string ExceptionMessage => Exception?.Message ?? string.Empty;

    /// <summary>
    /// Exception type name (if exception exists)
    /// </summary>
    public string ExceptionType => Exception?.TypeName ?? string.Empty;

    /// <summary>
    /// Full exception details including inner exceptions and stack traces (if exception exists)
    /// </summary>
    public string ExceptionStackTrace => Exception?.Details ?? string.Empty;

    /// <summary>
    /// Exception summary for display (type + message)
    /// </summary>
    public string ExceptionSummary
    {
        get
        {
            if (Exception == null) return string.Empty;

            var message = Exception.Message;
            if (message.Length > 100)
                message = message[..100] + "...";

            return $"{ExceptionType}: {message}";
        }
    }

    /// <summary>
    /// Console role for log level
    /// </summary>
    public MoVisualRole LogLevelRole => ObservableInstanceDisplayMapping.GetLogLevelRole(LogLevel);

    /// <summary>
    /// Log level icon
    /// </summary>
    public string LogLevelIcon => ObservableInstanceDisplayMapping.GetLogLevelIcon(LogLevel);

    #endregion

    #region Visual Roles

    /// <summary>
    /// Console role based on log level (preferred) or entry type fallback
    /// </summary>
    public MoVisualRole HistoryEntryRole
    {
        get
        {
            // Prefer log level role if available
            if (LogLevel.HasValue)
                return ObservableInstanceDisplayMapping.GetLogLevelRole(LogLevel);

            // Fallback to exception/transition logic
            return (IsException, IsStateTransition) switch
            {
                (true, true) => MoVisualRole.Warning,   // State change with exception
                (true, false) => MoVisualRole.Error,    // Exception without state change
                (false, true) => MoVisualRole.Info,     // Normal state change
                (false, false) => MoVisualRole.Neutral  // Message only
            };
        }
    }

    /// <summary>
    /// Icon for this history entry
    /// </summary>
    public string HistoryEntryIcon => (IsException, IsStateTransition) switch
    {
        (true, true) => MoIcons.Warning,     // State change with exception
        (true, false) => MoIcons.Error,           // Exception without state change
        (false, true) => MoIcons.ArrowLeftRight,       // Normal state change
        (false, false) => MoIcons.Info           // Message only
    };

    #endregion

    #region Helper Methods

    /// <summary>
    /// Formats state value for display (handles object? types)
    /// </summary>
    private static string FormatStateDisplay(object? state)
    {
        if (state == null) return "-";

        // Handle primitive types and common types
        if (state is string or int or long or bool or DateTime or Guid)
            return state.ToString() ?? "-";

        // Handle enums
        if (state.GetType().IsEnum)
            return state.ToString() ?? "-";

        // For complex objects, serialize to JSON (max 200 chars)
        try
        {
            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions
            {
                WriteIndented = false,
                MaxDepth = 3
            });
            return json.Length > 200 ? json[..200] + "..." : json;
        }
        catch
        {
            return state.GetType().GetCleanName();  // Fallback to type name
        }
    }

    #endregion
}
