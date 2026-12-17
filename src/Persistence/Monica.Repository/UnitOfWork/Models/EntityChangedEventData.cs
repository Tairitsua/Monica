using Monica.Repository.UnitOfWork.Abstractions;

namespace Monica.Repository.UnitOfWork.Models;

/// <summary>Carries the entity associated with a unit-of-work change notification.</summary>
/// <remarks>
/// Dispatch uses the concrete event type. Derive from <see cref="EntityChangedLocalEventHandler{TEntity}"/>
/// to handle all three changes locally through one subscription class.
/// </remarks>
/// <typeparam name="TEntity">The entity contract used for dispatch.</typeparam>
/// <param name="entity">The entity tracked by the unit of work.</param>
[Serializable]
public class EntityChangedEventData<TEntity>(TEntity entity)
{
    /// <summary>Gets the affected instance.</summary>
    public TEntity Entity { get; } = entity;
}

/// <summary>Identifies an insertion in the unit of work.</summary>
/// <param name="entity">The new entity.</param>
[Serializable]
public class EntityCreatedEventData<TEntity>(TEntity entity) : EntityChangedEventData<TEntity>(entity);

/// <summary>Identifies a modification in the unit of work.</summary>
/// <param name="entity">The modified entity.</param>
[Serializable]
public class EntityUpdatedEventData<TEntity>(TEntity entity) : EntityChangedEventData<TEntity>(entity);

/// <summary>Identifies a removal in the unit of work.</summary>
/// <param name="entity">The removed entity.</param>
[Serializable]
public class EntityDeletedEventData<TEntity>(TEntity entity) : EntityChangedEventData<TEntity>(entity);
