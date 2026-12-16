namespace Monica.Repository.Persistence.Exceptions;

/// <summary>A required entity could not be found in the current query scope.</summary>
public sealed class EntityNotFoundException(Type entityType, object? id)
    : Exception($"No {entityType.FullName} entity was found for key '{id}'.")
{
    /// <summary>The requested entity contract.</summary>
    public Type EntityType { get; } = entityType;

    /// <summary>The key passed to the repository.</summary>
    public object? Id { get; } = id;
}
