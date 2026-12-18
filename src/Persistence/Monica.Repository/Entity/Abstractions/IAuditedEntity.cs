using Monica.Repository.Persistence.Models;

namespace Monica.Repository.Entity.Abstractions;

/// <summary>Applies an entity's audit rules on tracked writes and opted-in native inserts.</summary>
/// <remarks>
/// Called once per captured change on the physical context before persistence extensions.
/// A deletion here is a soft delete. Physical deletes skip the callback.
/// Change only scalar fields on this instance. Do not perform I/O or traverse navigations.
/// Exceptions propagate to the caller. Import and restore rules belong to the entity.
/// </remarks>
public interface IAuditedEntity
{
    /// <summary>Applies the original operation kind and the current write's shared audit values.</summary>
    void ApplyAudit(PersistenceChangeKind kind, in AuditStamp stamp);
}

/// <summary>Immutable values shared by audited rows in one physical save or native insert.</summary>
/// <param name="Time">Deployment-local business time, or UTC when no deployment zone is configured.</param>
/// <param name="UserId">The scoped user ID, if available.</param>
/// <param name="UserName">The scoped user name, if available.</param>
public readonly record struct AuditStamp(DateTime Time, string? UserId, string? UserName);
