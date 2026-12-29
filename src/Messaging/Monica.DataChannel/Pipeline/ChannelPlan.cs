using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.DataChannel.Abstractions.Communication;

namespace Monica.DataChannel.Pipeline;

internal sealed record ChannelPlan(string Id, string? GroupId, IChannelEndpointOptions Local, IChannelEndpointOptions Peer,
    ChannelFlow Flow, ChannelDeliveryPlan? ToLocal, ChannelDeliveryPlan? ToPeer, TimeSpan DrainTimeout, Type? WriterType)
{
    internal void ValidateServices(IServiceProvider provider)
    {
        if (provider.GetService<IServiceProviderIsService>() is not { } registry) return;
        foreach (var direction in new[] { ToLocal, ToPeer }.OfType<ChannelDeliveryPlan>())
            for (var i = 0; i < direction.Steps.Length; i++)
                try { direction.Steps[i].ValidateServices(registry); }
                catch (InvalidOperationException error)
                {
                    throw new InvalidOperationException($"Channel '{Id}', {direction.Direction}, stage {i}: {error.Message}", error);
                }
    }

    internal async ValueTask<ChannelPipeline> BuildAsync(IServiceProvider services)
    {
        var logger = services.GetRequiredService<ILogger<ChannelPipeline>>();
        var metrics = services.GetService<Metrics.MessageMetrics>();
        var local = Create(Local);
        try
        {
            return new ChannelPipeline(this, local, Create(Peer), services, logger, metrics);
        }
        catch (Exception failure) when (local is not null)
        {
            try { await local.DisposeAsync(); }
            catch (Exception cleanup) { throw new PipelineRollbackException([failure, cleanup]); }
            throw;
        }

        CommunicationEndpointBase? Create(IChannelEndpointOptions options) => options is TransportOptions transport
            ? (CommunicationEndpointBase)ActivatorUtilities.CreateInstance(services, transport.EndpointType, transport)
            : null;
    }
}

internal sealed class PipelineRollbackException(IEnumerable<Exception> failures) : AggregateException(failures);
