using System.Reflection;
using System.Reflection.Emit;
using Monica.WebApi.ModelQuery.Models;

namespace Monica.WebApi.ModelQuery.Services;

/// <summary>Creates and caches public, named projection row types with value-based equality.</summary>
public static class RuntimeProjectionTypeFactory
{
    private static readonly ModuleBuilder _module = AssemblyBuilder
        .DefineDynamicAssembly(new AssemblyName("Monica.RuntimeProjections"), AssemblyBuilderAccess.Run)
        .DefineDynamicModule("Projections");
    private static readonly Lock _lock = new();
    private static readonly Dictionary<RuntimeProjectionTypeKey, Type> _types = [];
    private static int _nextTypeId;
    private static readonly MethodInfo _hashAdd = typeof(HashCode).GetMethods()
        .Single(method => method.Name == nameof(HashCode.Add) && method.IsGenericMethodDefinition && method.GetParameters().Length == 1);

    /// <summary>
    /// Returns the same type for the same ordered sequence of property names and CLR types.
    /// The type has a public parameterless constructor, readable/writable properties, and equality over all property values.
    /// </summary>
    /// <param name="properties">The nonempty ordered signature, with unique ordinal property names.</param>
    /// <returns>A sealed runtime class cached for the lifetime of the process.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="properties"/> is null.</exception>
    /// <exception cref="ArgumentException">The signature is empty or contains a blank name, missing type, or duplicate name.</exception>
    /// <remarks>Instances are mutable; do not change their property values while using them as hash keys.</remarks>
    public static Type GetOrCreateType(IReadOnlyList<RuntimeProjectionProperty> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        var key = new RuntimeProjectionTypeKey(properties);
        lock (_lock)
        {
            if (_types.TryGetValue(key, out var existing)) return existing;
            // Both type emission and publication belong to the same lock; ModuleBuilder is shared.
            var created = EmitType(key);
            _types.Add(key, created);
            return created;
        }
    }

    private static Type EmitType(RuntimeProjectionTypeKey key)
    {
        var builder = _module.DefineType($"Projection{_nextTypeId++}", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class);
        builder.DefineDefaultConstructor(MethodAttributes.Public);
        var fields = new FieldBuilder[key.Properties.Count];
        for (var index = 0; index < fields.Length; index++)
        {
            var (name, type) = key.Properties[index];
            var field = builder.DefineField($"_field{index}", type, FieldAttributes.Private);
            fields[index] = field;
            var property = builder.DefineProperty(name, PropertyAttributes.None, type, Type.EmptyTypes);
            const MethodAttributes ACCESSOR_ATTRIBUTES = MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig;
            var getter = builder.DefineMethod($"get_{name}", ACCESSOR_ATTRIBUTES, type, Type.EmptyTypes);
            var il = getter.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);
            property.SetGetMethod(getter);

            var setter = builder.DefineMethod($"set_{name}", ACCESSOR_ATTRIBUTES, typeof(void), [type]);
            il = setter.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, field);
            il.Emit(OpCodes.Ret);
            property.SetSetMethod(setter);
        }

        EmitEquals(builder, fields);
        EmitHashCode(builder, fields);
        return builder.CreateType()!;
    }

    private static void EmitEquals(TypeBuilder builder, IReadOnlyList<FieldBuilder> fields)
    {
        var method = builder.DefineMethod(nameof(Equals), MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig,
            typeof(bool), [typeof(object)]);
        var il = method.GetILGenerator();
        var equal = il.DefineLabel();
        var unequal = il.DefineLabel();
        var other = il.DeclareLocal(builder);

        // The emitted class is sealed, so isinst also enforces exact runtime type identity.
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Beq, equal);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Isinst, builder);
        il.Emit(OpCodes.Stloc, other);
        il.Emit(OpCodes.Ldloc, other);
        il.Emit(OpCodes.Brfalse, unequal);

        foreach (var field in fields)
        {
            var comparer = typeof(EqualityComparer<>).MakeGenericType(field.FieldType);
            il.Emit(OpCodes.Call, comparer.GetProperty(nameof(EqualityComparer<int>.Default))!.GetMethod!);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ldloc, other);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Callvirt, comparer.GetMethod(nameof(EqualityComparer<int>.Equals), BindingFlags.Public | BindingFlags.Instance,
                null, [field.FieldType, field.FieldType], null)!);
            il.Emit(OpCodes.Brfalse, unequal);
        }

        il.MarkLabel(equal);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        il.MarkLabel(unequal);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        builder.DefineMethodOverride(method, typeof(object).GetMethod(nameof(Equals), [typeof(object)])!);
    }

    private static void EmitHashCode(TypeBuilder builder, IReadOnlyList<FieldBuilder> fields)
    {
        var method = builder.DefineMethod(nameof(GetHashCode), MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig,
            typeof(int), Type.EmptyTypes);
        var il = method.GetILGenerator();
        var hash = il.DeclareLocal(typeof(HashCode));
        il.Emit(OpCodes.Ldloca, hash);
        il.Emit(OpCodes.Initobj, typeof(HashCode));
        foreach (var field in fields)
        {
            il.Emit(OpCodes.Ldloca, hash);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Call, _hashAdd.MakeGenericMethod(field.FieldType));
        }
        il.Emit(OpCodes.Ldloca, hash);
        il.Emit(OpCodes.Call, typeof(HashCode).GetMethod(nameof(HashCode.ToHashCode))!);
        il.Emit(OpCodes.Ret);
        builder.DefineMethodOverride(method, typeof(object).GetMethod(nameof(GetHashCode), Type.EmptyTypes)!);
    }

    private sealed class RuntimeProjectionTypeKey : IEquatable<RuntimeProjectionTypeKey>
    {
        private readonly (string Name, Type Type)[] _properties;
        private readonly int _hashCode;

        public RuntimeProjectionTypeKey(IReadOnlyList<RuntimeProjectionProperty> properties)
        {
            if (properties.Count == 0) throw new ArgumentException("A projection must contain at least one property.", nameof(properties));
            _properties = new (string, Type)[properties.Count];
            var names = new HashSet<string>(StringComparer.Ordinal);
            var hash = new HashCode();
            for (var index = 0; index < _properties.Length; index++)
            {
                var (name, type) = properties[index];
                if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Projection property names must not be blank.", nameof(properties));
                if (type is null) throw new ArgumentException($"Projection property '{name}' must have a CLR type.", nameof(properties));
                if (!names.Add(name)) throw new ArgumentException($"Duplicate projection property name: '{name}'.", nameof(properties));
                _properties[index] = (name, type);
                hash.Add(name, StringComparer.Ordinal);
                hash.Add(type);
            }
            _hashCode = hash.ToHashCode();
        }

        public IReadOnlyList<(string Name, Type Type)> Properties => _properties;

        public bool Equals(RuntimeProjectionTypeKey? other)
        {
            if (other is null || other._properties.Length != _properties.Length) return false;
            for (var index = 0; index < _properties.Length; index++)
            {
                var (name, type) = _properties[index];
                var (otherName, otherType) = other._properties[index];
                if (!string.Equals(name, otherName, StringComparison.Ordinal) || type != otherType) return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is RuntimeProjectionTypeKey other && Equals(other);
        public override int GetHashCode() => _hashCode;
    }
}
