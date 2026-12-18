using System.Text.Json.Serialization;
using Monica.Repository.Entity.Abstractions.Auditing;
using Monica.Repository.Persistence.Models;

namespace Monica.Repository.Entity.Abstractions;

/// <summary>Standard creation, modification and soft-deletion fields for an entity with explicit keys.</summary>
[Serializable]
public abstract class FullAuditedEntity : Entity, IAuditedEntity, IHasCreationTime, IHasSoftDelete
{
    /// <inheritdoc />
    public DateTime CreationTime { get; set; }

    /// <summary>Gets or sets the time of the last update or soft deletion.</summary>
    public DateTime? LastModificationTime { get; set; }

    /// <inheritdoc />
    public bool IsDeleted { get; set; }

    /// <summary>Gets or sets the recorded deletion time.</summary>
    public DateTime? DeletionTime { get; set; }

    /// <summary>Gets or sets the original creator ID.</summary>
    public string? CreatorId { get; set; }

    /// <summary>Gets or sets the recorded deleter ID.</summary>
    public string? DeleterId { get; set; }

    /// <summary>Gets or sets the user ID recorded at the last modification.</summary>
    public string? LastModifierId { get; set; }

    /// <summary>Preserves imported creation and deletion values and refreshes modification fields on every update.</summary>
    public virtual void ApplyAudit(PersistenceChangeKind kind, in AuditStamp stamp)
    {
        if (kind == PersistenceChangeKind.Created)
        {
            if (CreationTime == default) CreationTime = stamp.Time;
            if (string.IsNullOrEmpty(CreatorId)) CreatorId = stamp.UserId;
            return;
        }

        LastModificationTime = stamp.Time;
        LastModifierId = stamp.UserId;
        if (kind != PersistenceChangeKind.Deleted) return;

        DeletionTime ??= stamp.Time;
        if (string.IsNullOrEmpty(DeleterId)) DeleterId = stamp.UserId;
    }
}

/// <summary>Standard audit behavior with a single primary key.</summary>
/// <typeparam name="TPrimaryKey">The mapped key type.</typeparam>
[Serializable]
public abstract class FullAuditedEntity<TPrimaryKey> : FullAuditedEntity, IEntity<TPrimaryKey>
{
    /// <inheritdoc />
    [JsonInclude]
    public TPrimaryKey Id { get; set; } = default!;

    /// <inheritdoc />
    public override object?[] GetKeys() => [Id];
}
