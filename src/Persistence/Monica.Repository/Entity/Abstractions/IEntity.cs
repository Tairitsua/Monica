namespace Monica.Repository.Entity.Abstractions;

/// <summary>Provides the key values used to identify a persisted entity, including composite keys.</summary>
public interface IEntity
{
    /// <summary>Returns the values in the order of the mapped primary key columns.</summary>
    object?[] GetKeys();
}

/// <summary>Exposes a single key through <see cref="Id"/> for typed repository operations.</summary>
/// <typeparam name="TKey">The CLR type of the mapped key.</typeparam>
public interface IEntity<TKey> : IEntity
{
    /// <summary>Gets or sets the value returned as the sole element of <see cref="IEntity.GetKeys"/>.</summary>
    TKey Id { get; set; }
}
