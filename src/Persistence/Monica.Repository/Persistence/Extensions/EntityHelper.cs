using Monica.Repository.Entity.Abstractions;

namespace Monica.Repository.Persistence.Extensions;

/// <summary>Identity checks for detached entity graphs.</summary>
public static class EntityHelper
{
    /// <summary>
    /// Returns true when all key components are unassigned. Nonpositive Int32 and Int64 keys
    /// include EF temporary values. A non-null reference key counts as assigned.
    /// </summary>
    public static bool HasDefaultKeys(IEntity entity) => entity.GetKeys().All(static key => key switch
    {
        null => true,
        int number => number <= 0,
        long number => number <= 0,
        Guid id => id == Guid.Empty,
        ValueType value => value.Equals(Activator.CreateInstance(value.GetType())),
        _ => false
    });
}
