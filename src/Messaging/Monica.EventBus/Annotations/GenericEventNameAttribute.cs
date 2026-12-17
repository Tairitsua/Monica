namespace Monica.EventBus.Annotations;

/// <summary>Builds the wire name of a single-argument event from its payload contract.</summary>
[AttributeUsage(AttributeTargets.Class)]
public class GenericEventNameAttribute : Attribute, IEventNameProvider
{
    /// <summary>Optional text before the resolved payload name.</summary>
    public string? Prefix { get; set; }

    /// <summary>Optional text after the resolved payload name.</summary>
    public string? Postfix { get; set; }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">The event type does not have exactly one type argument.</exception>
    public virtual string GetName(Type eventType) =>
        eventType.GetGenericArguments() is [var payload]
            ? string.Concat(Prefix, EventNameAttribute.GetNameOrDefault(payload), Postfix)
            : throw new ArgumentException($"Event '{eventType}' must have exactly one type argument.", nameof(eventType));
}
