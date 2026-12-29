using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Monica.DataChannel.Abstractions.Communication;

namespace Monica.DataChannel.Pipeline;

internal sealed record ChannelDeliveryPlan(ChannelFlow Direction, ChannelStep[] Steps, bool HasReceiver, Type SourceType, Type DestinationType)
{
    internal int MiddlewareCount => Steps.Length - (HasReceiver ? 1 : 0);

    internal async ValueTask DeliverAsync(IServiceProvider services, object? message, ChannelWriteContext data, ChannelPipeline pipeline,
        CommunicationEndpointBase? destination, CancellationToken token)
    {
        if (Steps.Length == 0)
        {
            data.FailureStage = 0;
            await pipeline.DispatchAsync(destination!, message, data);
            token.ThrowIfCancellationRequested();
            return;
        }

        var scope = services.CreateAsyncScope();
        var owned = new List<object>(Steps.Length);
        List<Exception>? failures = null;
        var index = 0;
        try
        {
            var context = new ChannelContext(pipeline.Id, Direction, 0, pipeline.Generation);
            for (; index < Steps.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var step = Steps[index];
                var instance = step.Activate(scope.ServiceProvider);
                owned.Add(instance);
                var stage = pipeline.CurrentGeneration!.GetStage(Direction, index, pipeline);
                var applicationWrite = HasReceiver && index == MiddlewareCount && Direction == ChannelFlow.LocalToPeer;
                if (applicationWrite) data.BeginWrite();
                var result = await step.InvokeAsync(instance, message, context with { StageIndex = index, Stage = stage }, token);
                if (applicationWrite) data.CompleteWrite();
                token.ThrowIfCancellationRequested();
                if (result.Filter.ReasonCode is not null)
                {
                    stage.RecordFilter();
                    data.Filter = result.Filter;
                    break;
                }
                message = result.Message;
            }
            if (!HasReceiver && data.Filter.ReasonCode is null)
            {
                await pipeline.DispatchAsync(destination!, message, data);
            }
        }
        catch (Exception error)
        {
            data.FailureStage = index;
            (failures ??= []).Add(error);
        }
        for (var i = owned.Count - 1; i >= 0; i--)
        {
            try
            {
                if (owned[i] is IAsyncDisposable asynchronous) await asynchronous.DisposeAsync();
                else if (owned[i] is IDisposable disposable) disposable.Dispose();
            }
            catch (Exception error)
            {
                if (failures is null) data.FailureStage = i;
                (failures ??= []).Add(error);
            }
        }
        try { await scope.DisposeAsync(); }
        catch (Exception error) { (failures ??= []).Add(error); }
        if (failures is { Count: 1 }) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures is not null) throw new AggregateException(failures);
        token.ThrowIfCancellationRequested();
    }
}
