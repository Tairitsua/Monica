using System.Text.Json.Serialization;

namespace Monica.Repository.Entity.Abstractions;

/// <summary>Base entity with an ordered set of key components.</summary>
[Serializable]
public abstract class Entity : IEntity
{
    /// <inheritdoc />
    public abstract object?[] GetKeys();

    /// <inheritdoc />
    public override string ToString() => $"[ENTITY: {GetType().Name}] Keys = {string.Join(", ", GetKeys())}";
}

/// <summary>Base entity with a single application-assigned key.</summary>
[Serializable]
public abstract class Entity<TKey> : Entity, IEntity<TKey>
{
    /// <summary>Identity preserved during loading, retries and replication.</summary>
    [JsonInclude]
    public TKey Id { get; set; } = default!;

    /// <inheritdoc />
    public override object?[] GetKeys() => [Id];

    /// <inheritdoc />
    public override string ToString() => $"[ENTITY: {GetType().Name}] Id = {Id}";
}
