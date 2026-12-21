using Monica.Core.Execution;
using System.Diagnostics.CodeAnalysis;

namespace Monica.Repository.UnitOfWork.Abstractions;

/// <summary>
/// The active operation's persistence session. The execution boundary owns commit and rollback;
/// the dependency-injection scope owns its contexts. Never share a session between concurrent operations.
/// </summary>
public interface IUnitOfWork
{
    /// <summary>Gets the operation identity.</summary>
    Guid Id { get; }

    /// <summary>Gets the immutable root operation's read-only capability, including for nested participants.</summary>
    /// <remarks>A read-only root permits reads but rejects Monica-managed writes and transactional events.</remarks>
    bool IsReadOnly { get; }

    /// <summary>Flushes staged changes without committing, only during an active writable operation.</summary>
    /// <remarks>Not available in read-only roots or during the owner's final flush, finalization, or after completion.</remarks>
    /// <exception cref="TransactionRollbackOnlyException">The operation must roll back.</exception>
    /// <exception cref="InvalidOperationException">Writes are not permitted in the current operation or phase.</exception>
    Task<int> FlushAsync(CancellationToken cancellationToken = default);

    /// <summary>Schedules an awaited, in-process action after the owning database transaction commits.</summary>
    /// <remarks>
    /// A nested participant registers on the owner. Actions run in registration order outside the completed
    /// execution context, after transaction disposal. Rollback or commit failure discards them. A callback
    /// exception or cancellation stops subsequent actions. The owner throws <see cref="TransactionPostCommitException"/>
    /// with the original cause and leaves <see cref="FirstFailure"/> null. Do not replay the write.
    /// Use the Outbox for reliable delivery. The completed manager cannot be reused.
    /// </remarks>
    /// <exception cref="InvalidOperationException">There is no active writable database transaction.</exception>
    void OnCommitted(Func<Task> action);

    /// <summary>Gets the first failure that required rollback, or null while the transaction is healthy.</summary>
    ExecutionTransactionFailure? FirstFailure { get; }

    /// <summary>Aborts the active operation and immediately throws, retaining the first rollback cause.</summary>
    /// <param name="failure">The explicit reason, or null for a generic abort. Later aborts never overwrite the first cause.</param>
    /// <remarks>
    /// Returned business failures and exceptions caught before the owning boundary do not automatically roll back.
    /// Developers must inspect child outcomes and call this method when continuing would violate the operation's contract.
    /// Catching the abort exception cannot restore commit eligibility. The owning boundary performs database rollback.
    /// </remarks>
    /// <exception cref="TransactionRollbackOnlyException">Always thrown for an active operation.</exception>
    /// <exception cref="InvalidOperationException">There is no active operation, or the operation has ended.</exception>
    [DoesNotReturn]
    void Abort(ExecutionTransactionFailure? failure = null);
}
