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
    /// <summary>Executes the same method pipeline for typed clients and transport receivers.</summary>
    public static readonly ExecutionPoint Operation = new("application.operation");
}
