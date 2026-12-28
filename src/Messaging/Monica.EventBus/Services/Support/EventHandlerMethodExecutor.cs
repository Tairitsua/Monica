using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Execution;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Models;

namespace Monica.EventBus.Services.Support;

internal delegate Task EventHandlerMethodExecutorAsync(
    IEventHandler target,
    object parameter,
    IEventSubscription subscription,
    IServiceProvider serviceProvider,
    CancellationToken cancellationToken);

internal interface IEventHandlerMethodExecutor
{
    EventHandlerMethodExecutorAsync ExecutorAsync { get; }
}

internal sealed class EventHandlerMethodExecutor<TEvent> : IEventHandlerMethodExecutor
    where TEvent : class
{
    public EventHandlerMethodExecutorAsync ExecutorAsync =>
        EventHandlerExecutionAdapter<TEvent>.ExecuteAsync;
}

internal static class EventHandlerExecutionAdapter<TEvent>
    where TEvent : class
{
    public static async Task ExecuteAsync(
        IEventHandler target,
        object parameter,
        IEventSubscription subscription,
        IServiceProvider serviceProvider,
        CancellationToken cancellationToken)
    {
        if (parameter is not TEvent eventData)
        {
            throw new ArgumentException(
                $"Event payload type '{parameter.GetType().FullName}' does not match '{typeof(TEvent).FullName}'.",
                nameof(parameter));
        }

        var handlerType = target.GetType();
        var contract = typeof(IEventHandler<TEvent>);
        var point = EventBusExecutionPoints.Handler;
        var descriptor = ExecutionDescriptor.ForInterface<TEvent, ExecutionUnit>(
            point,
            handlerType,
            contract,
            isBusinessOperation: true,
            transactionMode: ExecutionTransactionMode.Automatic);
        var features = new ExecutionFeatureCollection();
        features.Set(new EventHandlerExecutionFeature(
            subscription.Id,
            subscription.TopicName,
            subscription.ServiceKey,
            subscription.IsAutoDiscovered) { ReceiverInstanceId = subscription.ReceiverInstanceId });
        // Each delivery owns its handler scope, including immediate local delivery during another command.
        using var delivery = serviceProvider.GetService<ExecutionScopeContext>()?.Suspend();
        await serviceProvider.GetRequiredService<IExecutionPipeline>()
            .ExecuteAsync(
                descriptor,
                eventData,
                target,
                () => ((IEventHandler<TEvent>)target).HandleEventAsync(eventData, cancellationToken),
                cancellationToken,
                features)
            .ConfigureAwait(false);
    }

}
