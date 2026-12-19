using System.Data;

namespace Monica.Repository.UnitOfWork.Models;

/// <summary>Settings for one local transaction or a nested participant.</summary>
/// <param name="DbContextTypes">
/// Explicit participant types. Null selects the single UnitOfWork-registered context (or no context).
/// An empty list starts a logical operation. Reads may proceed and nested work may enlist a participant.
/// Direct saves require a participant. Pending changes made before selection must have an owner by flush time.
/// Multiple contexts require this explicit selection, the same DbConnection instance and relational provider.
/// Independent databases and shards cannot participate in one local transaction.
/// </param>
/// <param name="IsolationLevel">Null uses the database provider's default isolation.</param>
/// <param name="CommandTimeout">Optional command timeout applied to every participant.</param>
/// <param name="IsReadOnly">
/// Defaults to false. Declares the immutable root operation capability, not a lexical read-only scope. A read-only
/// root permits database and snapshot reads, ordinary non-Outbox EventBus publication, and independently committed
/// operations. It rejects even empty SaveChanges calls, FlushAsync, ExecuteSnapshotWriteAsync, non-empty IBulkWriter
/// operations, domain-event queueing, Outbox publication, Inbox handling, and nested writable RunAsync calls.
/// Nested read-only participants inherit the root's capability. Healthy read-only roots commit without flushing.
/// This is a managed contract, not SQL write detection: callers must not write through raw ExecuteSqlRaw or
/// ExecuteUpdateAsync, or stage changes through EfRepository.Add or tracked entity mutations without saving.
/// </param>
public sealed record UnitOfWorkScopeOptions(
    IReadOnlyList<Type>? DbContextTypes = null,
    IsolationLevel? IsolationLevel = null,
    TimeSpan? CommandTimeout = null,
    bool IsReadOnly = false);
