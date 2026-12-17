namespace Monica.EventBus.Annotations;

/// <summary>Assigns a stable wire name to an event contract.</summary>
/// <param name="name">The event name shared by publishers and consumers.</param>
[AttributeUsage(AttributeTargets.Class)]
public class EventNameAttribute(string name) : Attribute, IEventNameProvider
{
    /// <summary>Gets the declared wire name.</summary>
    public virtual string Name { get; } = name;

    /// <inheritdoc />
    public string GetName(Type eventType) => Name;

    /// <summary>Resolves the wire name of <typeparamref name="TEvent"/>.</summary>
    public static string GetNameOrDefault<TEvent>() => GetNameOrDefault(typeof(TEvent));

    /// <summary>Uses the first declared or inherited name provider, defaulting to the CLR full name.</summary>
    public static string GetNameOrDefault(Type eventType)
    {
        foreach (var attribute in eventType.GetCustomAttributes(inherit: true))
        {
            if (attribute is IEventNameProvider provider)
                return provider.GetName(eventType);
        }

        return eventType.FullName!;
    }
}
