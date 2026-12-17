namespace Monica.ApplicationModel.Annotations;

/// <summary>Documents the element type of a projected HTTP collection or stream.</summary>
/// <remarks>The declared CLR return type still controls invocation and serialization.</remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class CollectionResponseAttribute(Type elementType) : Attribute
{
    /// <summary>Gets the item type to describe in place of an <c>object</c> element in the declared result.</summary>
    public Type ElementType { get; } = elementType;
}
