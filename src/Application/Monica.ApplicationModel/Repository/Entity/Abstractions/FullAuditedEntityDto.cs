using Monica.Repository.Entity.Abstractions.Auditing;

namespace Monica.Repository.Entity.Abstractions;

/// <summary>
/// Carries creation, modification and soft-deletion details alongside entity data.
/// </summary>
[Serializable]
public abstract class FullAuditedEntityDto : EntityDto, IHasCreationTime, IHasSoftDelete
{
    public DateTime CreationTime { get; set; }
    public DateTime? LastModificationTime { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletionTime { get; set; }
    public string? CreatorId { get; set; }
    public string? DeleterId { get; set; }
    public string? LastModifierId { get; set; }
}

/// <summary>
/// Carries creation, modification and soft-deletion details alongside entity data.
/// </summary>
/// <typeparam name="TPrimaryKey">The key type of the source entity.</typeparam>
[Serializable]
public abstract class FullAuditedEntityDto<TPrimaryKey> : EntityDto<TPrimaryKey>, IHasCreationTime, IHasSoftDelete
{
    public DateTime CreationTime { get; set; }
    public DateTime? LastModificationTime { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletionTime { get; set; }
    public string? CreatorId { get; set; }
    public string? DeleterId { get; set; }
    public string? LastModifierId { get; set; }
}
