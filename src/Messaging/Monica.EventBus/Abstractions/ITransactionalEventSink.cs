using Monica.EventBus.Models;

namespace Monica.EventBus.Abstractions;

/// <summary>Prepares and stages required events within the current writable operation.</summary>
public interface ITransactionalEventSink
{
    /// <summary>
    /// Validates active writable operation ownership before synchronous preparation, then stages the complete
    /// captured batch without committing. Staging is unavailable while the Outbox owner is saving or the
    /// operation is completing. Exceptions propagate; a caller that handles them must
    /// explicitly abort if partially staged work must not commit.
    /// </summary>
    ValueTask StageAsync(Func<IReadOnlyList<EventMessage>> prepare, CancellationToken cancellationToken);
}
