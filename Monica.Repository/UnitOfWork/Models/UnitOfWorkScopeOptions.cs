using System.Data;

namespace Monica.Repository.UnitOfWork.Models;

/// <summary>Settings for one local transaction or a nested participant.</summary>
/// <param name="DbContextTypes">
/// Explicit participant types. Null selects the single UnitOfWork-registered context (or no context).
/// Multiple contexts require this explicit selection, the same DbConnection instance and relational provider.
/// Independent databases and shards cannot participate in one local transaction.
/// </param>
/// <param name="IsolationLevel">Null uses the database provider's default isolation.</param>
/// <param name="CommandTimeout">Optional command timeout applied to every participant.</param>
/// <param name="IsReadOnly">
/// Declares a Query boundary. A read-only root may own a consistency transaction but never publishes: queueing a
/// domain event, staging a durable event, or saving changes that raise entity-change projections throws
/// <see cref="InvalidOperationException"/> before anything is written. Other changes are not saved automatically.
/// A nested Query still joins the caller's physical transaction and follows the root's writability; failure handling
/// is identical for queries and commands. This is a contract, not SQL write detection.
/// </param>
public sealed record UnitOfWorkScopeOptions(
    IReadOnlyList<Type>? DbContextTypes = null,
    IsolationLevel? IsolationLevel = null,
    TimeSpan? CommandTimeout = null,
    bool IsReadOnly = false);
