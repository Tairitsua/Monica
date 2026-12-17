namespace Monica.Repository.Entity.Abstractions;

/// <summary>Base for transfer models that describe an entity without exposing its persistence contract.</summary>
[Serializable]
public abstract class EntityDto : IEntityDto
{
    /// <inheritdoc />
    public override string ToString() => $"[DTO: {GetType().Name}]";
}

/// <summary>Identifies a transferred entity by its single key.</summary>
/// <typeparam name="TKey">The key type shared with the entity.</typeparam>
[Serializable]
public abstract class EntityDto<TKey> : EntityDto, IEntityDto<TKey>
{
    /// <summary>Gets or sets the key used to address the source entity.</summary>
    public TKey Id { get; set; } = default!;

    /// <inheritdoc />
    public override string ToString() => $"{base.ToString()} Id = {Id}";
}
