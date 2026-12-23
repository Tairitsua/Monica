using Monica.EventBus.Models;

namespace Monica.Repository.Outbox.Services;

internal interface IOutboxStoreContext
{
    bool HasOutbox { get; }
    bool HasPendingOutboxMessages { get; }
    bool IsSaving { get; }
    void StagePreparedMessage(EventMessage message);
    void NotifyCommitted();
}
