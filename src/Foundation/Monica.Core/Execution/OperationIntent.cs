using System.Diagnostics;

namespace Monica.Core.Execution;

/// <summary>Application intent supplied by the declared method, independently of its input or transport.</summary>
public enum OperationIntent
{
    /// <summary>Execution outside the operation model.</summary>
    Unspecified,
    /// <summary>May change application state.</summary>
    Command,
    /// <summary>Read-only application operation.</summary>
    Query
}

/// <summary>Execution point shared by all application operation adapters.</summary>
public static class ApplicationExecutionPoints
{
    /// <summary>The activity source automatically subscribed by Monica OpenTelemetry tracing.</summary>
    public const string ActivitySourceName = "Monica.Application.Invocation";

    private static readonly ActivitySource Source = new(ActivitySourceName);

    /// <summary>Starts a logical operation or outgoing client span when the source has listeners.</summary>
    public static Activity? StartActivity(string operationId, ActivityKind kind)
    {
        var activity = Source.StartActivity(operationId, kind);
        activity?.SetTag("monica.operation.id", operationId);
        return activity;
    }

    /// <summary>Executes the same method pipeline for typed clients and transport receivers.</summary>
    public static readonly ExecutionPoint Operation = new("application.operation");
}
