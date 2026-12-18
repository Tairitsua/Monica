namespace Monica.EventBus.Events;

/// <summary>
/// Identifies a domain event payload for the building-block catalog.
/// </summary>
/// <remarks>The publisher and handler contracts determine delivery independently of this marker.</remarks>
public interface IDomainEvent;
