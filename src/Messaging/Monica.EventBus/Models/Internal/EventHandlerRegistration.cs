using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Annotations;

namespace Monica.EventBus.Models.Internal;

/// <summary>A closed handler contract discovered for the default bus.</summary>
public sealed record EventHandlerRegistration(Type HandlerType, Type EventType, string TopicName)
{
    /// <summary>Discovers a single delivery shape per handler and event.</summary>
    public static IEnumerable<EventHandlerRegistration> CreateFromHandlerType(Type handlerType)
    {
        if (handlerType.ContainsGenericParameters) return [];
        var registrations = new List<EventHandlerRegistration>();
        foreach (var contract in handlerType.GetInterfaces().Where(x => x.IsGenericType))
        {
            var kind = contract.GetGenericTypeDefinition();
            if (kind != typeof(IEventHandler<>) && kind != typeof(IBatchEventHandler<>)) continue;
            var type = contract.GenericTypeArguments[0];
            if (registrations.Any(x => x.EventType == type))
                throw new InvalidOperationException($"Handler '{handlerType.FullName}' must choose one delivery contract per event.");
            registrations.Add(new(handlerType, type, EventNameAttribute.GetNameOrDefault(type)));
        }
        return registrations;
    }
}
