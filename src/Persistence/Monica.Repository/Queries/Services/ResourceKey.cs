using System.Linq.Expressions;
using Monica.ModelQuery.Exceptions;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Entity.Abstractions.Auditing;
using Monica.Repository.Persistence.Extensions;

namespace Monica.Repository.Queries.Services;

internal abstract class ResourceKey<TEntity>
{
    public static readonly ResourceKey<TEntity> Instance = Create();

    private static ResourceKey<TEntity> Create()
    {
        var key = typeof(TEntity).GetInterfaces().Single(type =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEntity<>));
        var implementation = typeof(ResourceKey<,>).MakeGenericType(typeof(TEntity), key.GetGenericArguments()[0]);
        return (ResourceKey<TEntity>)Activator.CreateInstance(implementation)!;
    }

    public abstract string? GetCursor<T>(T row);
    public abstract IQueryable<TEntity> ThenByKey(IOrderedQueryable<TEntity> ordered);
    public abstract IQueryable<TEntity> ApplyDefaultSorting(IQueryable<TEntity> query);
    public abstract IQueryable<TEntity> FilterByKeyset(IQueryable<TEntity> query, string cursor);
}

internal sealed class ResourceKey<TEntity, TKey> : ResourceKey<TEntity> where TEntity : class, IEntity<TKey>
{
    public override string? GetCursor<T>(T row) => row is IEntityDto<TKey> dto ? dto.Id?.ToString() : null;

    public override IQueryable<TEntity> ThenByKey(IOrderedQueryable<TEntity> ordered)
        => ordered.ThenBy(entity => entity.Id);

    public override IQueryable<TEntity> ApplyDefaultSorting(IQueryable<TEntity> query)
    {
        if (query.HasBeenOrdered(out var ordered))
        {
            return typeof(IHasCreationTime).IsAssignableFrom(typeof(TEntity))
                ? ordered.ThenByDescending(entity => ((IHasCreationTime)entity).CreationTime).ThenByDescending(entity => entity.Id)
                : ordered.ThenByDescending(entity => entity.Id);
        }

        return typeof(IHasCreationTime).IsAssignableFrom(typeof(TEntity))
            ? query.OrderByDescending(entity => ((IHasCreationTime)entity).CreationTime).ThenByDescending(entity => entity.Id)
            : query.OrderByDescending(entity => entity.Id);
    }

    /// <summary>Continues the effective ordering after the entity key supplied by the previous page.</summary>
    public override IQueryable<TEntity> FilterByKeyset(IQueryable<TEntity> query, string cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return query;
        TKey keyValue;
        try
        {
            keyValue = typeof(TKey) == typeof(Guid)
                ? (TKey)(object)Guid.Parse(cursor)
                : (TKey)Convert.ChangeType(cursor, typeof(TKey), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new ModelQueryNormalizationException($"Invalid cursor for the {typeof(TKey).Name} resource key.");
        }

        if (query.Expression is MethodCallExpression { Arguments.Count: 2 } order
            && order.Method.DeclaringType == typeof(Queryable)
            && order.Method.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending)
            && order.Arguments[1] is UnaryExpression { Operand: LambdaExpression { Body: MemberExpression member } selector }
            && member.Expression == selector.Parameters[0] && member.Member.Name == nameof(IEntity<TKey>.Id))
        {
            Expression left = member;
            Expression right = Expression.Constant(keyValue, typeof(TKey));
            if (typeof(TKey) == typeof(Guid) || typeof(TKey) == typeof(string) || typeof(TKey) == typeof(bool))
            {
                left = Expression.Call(member, nameof(IComparable<TKey>.CompareTo), Type.EmptyTypes, right);
                right = Expression.Constant(0);
            }

            var predicate = order.Method.Name == nameof(Queryable.OrderBy)
                ? Expression.GreaterThan(left, right)
                : Expression.LessThan(left, right);
            return query.Where(Expression.Lambda<Func<TEntity, bool>>(predicate, selector.Parameters));
        }

        // A key alone does not encode a composite sort. Let the provider compare each candidate with
        // the anchor using the exact order, including custom selectors, collation and null placement.
        return query.Where(row => !row.Id!.Equals(keyValue) &&
            query.Where(candidate => candidate.Id!.Equals(row.Id) || candidate.Id.Equals(keyValue))
                .Select(candidate => candidate.Id).First()!.Equals(keyValue));
    }

}
