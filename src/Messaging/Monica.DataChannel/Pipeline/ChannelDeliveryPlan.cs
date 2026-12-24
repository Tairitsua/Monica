using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Monica.DataChannel.Abstractions.Pipeline;

namespace Monica.DataChannel.Pipeline;

internal sealed record ChannelDeliveryPlan(ChannelFlow Direction, ChannelStep[] Steps, bool HasReceiver, Type SourceType, Type DestinationType)
{
    internal int MiddlewareCount => Steps.Length - (HasReceiver ? 1 : 0);

    internal async ValueTask DeliverAsync(IServiceProvider services, ChannelDataContext data, ChannelPipeline pipeline,
        IPipelineEndpoint destination, CancellationToken token)
    {
        if (Steps.Length == 0)
        {
            data.FailureStage = 0;
            await pipeline.DispatchAsync(destination, data);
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
            object? value = data.Data;
            for (; index < Steps.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var step = Steps[index];
                var instance = step.Activate(scope.ServiceProvider);
                owned.Add(instance);
                var stage = pipeline.CurrentGeneration!.GetStage(Direction, index, pipeline);
                var result = await step.InvokeAsync(instance, value, context with { StageIndex = index, Stage = stage }, token);
                token.ThrowIfCancellationRequested();
                if (result.Filter.ReasonCode is { } reason)
                {
                    stage.RecordFilter();
                    data.FilterReason = reason;
                    break;
                }
                value = result.Message;
            }
            if (!HasReceiver && data.FilterReason is null)
            {
                data.Data = value;
                await pipeline.DispatchAsync(destination, data);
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
