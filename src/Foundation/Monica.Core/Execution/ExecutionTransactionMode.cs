namespace Monica.Core.Execution;

/// <summary>
/// Controls whether the registered unit-of-work behavior starts a unit of work when none is active.
/// Both modes join an active unit of work in the current scope.
/// </summary>
public enum ExecutionTransactionMode
{
    /// <summary>
    /// Joins the caller's unit of work if one exists. Otherwise the method runs without an automatic
    /// unit of work. This is the default for queries.
    /// </summary>
    Inherit = 0,

    /// <summary>
    /// Joins the caller's unit of work or starts one for this execution. This is the default for commands.
    /// The owner commits on normal completion, including a returned business failure. An explicit abort
    /// or an exception escaping the owner rolls back the operation.
    /// </summary>
    Automatic = 1
}
