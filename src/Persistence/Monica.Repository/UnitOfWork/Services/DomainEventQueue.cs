using Microsoft.Extensions.DependencyInjection;
using Monica.Repository.UnitOfWork.Abstractions;

namespace Monica.Repository.UnitOfWork.Services;

internal sealed class DomainEventQueue(IServiceProvider services, UnitOfWorkManager manager) : IDomainEventQueue
{
    private readonly Queue<Func<CancellationToken, Task>> _events = new();

    public void Enqueue<TEvent>(TEvent domainEvent) where TEvent : class
    {
        manager.EnsureWritableOperation("queue a domain event");
        ArgumentNullException.ThrowIfNull(domainEvent);
        _events.Enqueue(async token =>
        {
            foreach (var handler in services.GetServices<IDomainEventHandler<TEvent>>())
            {
                manager.ThrowIfRollbackOnly("drain domain events");
                await handler.HandleAsync(domainEvent, token);
            }
        });
    }

    public async Task DrainAsync(int maximumEvents, CancellationToken token)
    {
        var count = 0;
        while (_events.TryDequeue(out var handle))
        {
            manager.ThrowIfRollbackOnly("drain domain events");
            token.ThrowIfCancellationRequested();
            if (++count > maximumEvents)
                throw new InvalidOperationException("Domain event limit exceeded; a handler cycle may exist.");
            await handle(token);
        }
    }

    public void Clear() => _events.Clear();
}
