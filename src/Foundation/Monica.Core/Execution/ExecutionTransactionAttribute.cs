using System.Data;

namespace Monica.Core.Execution;

/// <summary>
/// Overrides automatic unit-of-work participation and optional database context selection on an execution entry method.
/// </summary>
/// <remarks>
/// The execution adapter supplies the default mode. Commands default to <see cref="ExecutionTransactionMode.Automatic"/>
/// and queries to <see cref="ExecutionTransactionMode.Inherit"/>. Both join an active unit of work.
/// Automatic saving and commit require the registered unit-of-work behavior and participating relational contexts.
/// Apply the declaration to the execution method. Overrides inherit the base method's declaration.
/// </remarks>
/// <param name="mode">The transaction policy that overrides this method's execution default.</param>
[AttributeUsage(AttributeTargets.Method, Inherited = true)]
public sealed class ExecutionTransactionAttribute(ExecutionTransactionMode mode) : Attribute
{
    /// <summary>Gets the transaction policy owned by this boundary.</summary>
    public ExecutionTransactionMode Mode { get; } = mode;

    /// <summary>
    /// Gets or sets the ordered database context types for an automatic unit of work. Defaults to an empty array,
    /// which uses the registered default context selection.
    /// </summary>
    /// <remarks>
    /// The first context owns the transaction and any Inbox or Outbox rows. Additional contexts must share the same
    /// connection instance and relational provider. The persistence module validates context registration and provider
    /// support. Types must be non-null and distinct; selection cannot be combined with
    /// <see cref="ExecutionTransactionMode.Inherit"/>. Explicit execution scope options take precedence over this selection.
    /// </remarks>
    public Type[] DbContextTypes { get; set; } = [];

    /// <summary>Gets or sets the required isolation. Unspecified, the default, uses the provider's default.</summary>
    /// <remarks>
    /// Requires Automatic. A nested declaration must match the already-open transaction's isolation;
    /// it cannot upgrade or replace that transaction. Explicit execution scope options take precedence.
    /// </remarks>
    public IsolationLevel IsolationLevel { get; set; } = IsolationLevel.Unspecified;
}
