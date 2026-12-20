using Monica.Repository.UnitOfWork.Models;

namespace Monica.Repository.UnitOfWork.Abstractions;

/// <summary>
/// Runs a single operation in the current DI scope. Nested calls join it using the same manager.
/// A manager from a different scope cannot replace an active unit of work. An independent API call creates
/// its own execution boundary before resolving its manager. The manager never creates or disposes the scope.
/// </summary>
public interface IUnitOfWorkManager
{
    /// <summary>Gets the active session, including its flush and finalization phases, or null before activation and at completion.</summary>
    IUnitOfWork? Current { get; }

    /// <summary>Runs work and commits after normal completion; an explicit abort or escaping exception rolls back.</summary>
    /// <remarks>
    /// Only the outermost call owns completion. Exceptions caught by its delegate, including nested exceptions,
    /// do not automatically request rollback. Nested options may enlist compatible contexts but cannot replace
    /// active isolation, command timeout, or the root's writability. Nested writable work (including null options)
    /// cannot join a read-only root. Rollback uses an uncanceled cleanup token.
    /// An exception from <see cref="IUnitOfWork.OnCommitted"/> propagates after a successful commit.
    /// Do not replay the original write on callback failure.
    /// </remarks>
    Task RunAsync(Func<Task> work, UnitOfWorkScopeOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs work and commits on normal completion regardless of the returned business result or status.
    /// An exception escaping the outermost operation or an explicit <see cref="IUnitOfWork.Abort"/> rolls back.
    /// Completion or failure makes this scope terminal. Retry failed writes in a fresh scope.
    /// Callback failures from <see cref="IUnitOfWork.OnCommitted"/> occur after the commit and cannot roll it back.
    /// </summary>
    Task<T> RunAsync<T>(Func<Task<T>> work, UnitOfWorkScopeOptions? options = null, CancellationToken cancellationToken = default);
}
