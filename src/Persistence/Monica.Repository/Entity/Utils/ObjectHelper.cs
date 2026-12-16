using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Monica.Repository.Entity.Utils;

/// <summary>Writes public entity properties, including those with non-public setters.</summary>
public static class ObjectHelper
{
    private static readonly ConditionalWeakTable<Type, ConcurrentDictionary<string, PropertyInfo?>> Setters = new();

    /// <summary>Evaluates the factory only when the selected property has a setter on the runtime type.</summary>
    public static void TrySetProperty<TObject, TValue>(TObject obj, Expression<Func<TObject, TValue>> propertySelector,
        Func<TValue> valueFactory) where TObject : class =>
        Resolve(obj, propertySelector)?.SetValue(obj, valueFactory());

    /// <summary>Evaluates the factory against the entity only for a writable, directly selected property.</summary>
    public static void TrySetProperty<TObject, TValue>(TObject obj, Expression<Func<TObject, TValue>> propertySelector,
        Func<TObject, TValue> valueFactory) where TObject : class =>
        Resolve(obj, propertySelector)?.SetValue(obj, valueFactory(obj));

    internal static void Set(object entity, string name, object? value) =>
        Setter(entity.GetType(), name)?.SetValue(entity, value);

    private static PropertyInfo? Resolve(object entity, LambdaExpression selector)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } cast
            ? cast.Operand : selector.Body;
        return body is MemberExpression { Member: PropertyInfo property } member && member.Expression == selector.Parameters[0]
            ? Setter(entity.GetType(), property.Name)
            : null;
    }

    private static PropertyInfo? Setter(Type type, string name) =>
        Setters.GetOrCreateValue(type).GetOrAdd(name, static (key, runtimeType) =>
        {
            var property = runtimeType.GetProperty(key, BindingFlags.Public | BindingFlags.Instance);
            // An inherited private setter is visible only from the declaring type.
            if (property is { CanWrite: false, DeclaringType: { } owner } && owner != runtimeType)
                property = owner.GetProperty(key);
            return property is { CanWrite: true } ? property : null;
        }, type);
}
