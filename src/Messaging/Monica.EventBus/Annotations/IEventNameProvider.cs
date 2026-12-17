namespace Monica.EventBus.Annotations;

/// <summary>Supplies the wire identity of an event for publication and subscription.</summary>
public interface IEventNameProvider
{
    /// <summary>Resolves the name for the actual event type, including closed generic arguments.</summary>
    string GetName(Type eventType);
}
