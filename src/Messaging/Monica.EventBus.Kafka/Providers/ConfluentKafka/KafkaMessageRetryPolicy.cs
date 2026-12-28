using Microsoft.Extensions.Options;
using Monica.EventBus.Services.Support;
using Monica.Modules;

namespace Monica.EventBus.Kafka.Providers.ConfluentKafka;

/// <summary>
/// Bounds processing attempts for one Kafka delivery.
/// </summary>
/// <remarks>
/// The callback must enter a fresh receive scope on each attempt. Transport acknowledgment and dead-letter
/// forwarding belong to the provider after this policy completes. The budget is local to this invocation;
/// broker redelivery after a restart or failed acknowledgment starts a new budget.
/// </remarks>
internal sealed class KafkaMessageRetryPolicy(IOptions<ModuleEventBusKafkaOption> options)
{
    private readonly int _retryCount = options.Value.MessageRetryCount;

    /// <summary>
    /// Executes the callback once, then retries any failure up to the configured count. Throws the final
    /// failure when exhausted. Cancellation of <paramref name="cancellationToken"/> stops processing
    /// without retrying. A subscription that closed before delivery refuses admission immediately. A callback's independent
    /// cancellation consumes the ordinary retry budget.
    /// </summary>
    public async Task ExecuteAsync(Func<Task> handle, CancellationToken cancellationToken)
    {
        for (var retry = 0; ; retry++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await handle().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return;
            }
            catch (Exception error) when (error is not EventDeliveryNotAcceptedException && !cancellationToken.IsCancellationRequested && retry < _retryCount)
            {
                // Each invocation re-enters the receive pipeline after the attempt callback exits.
            }
        }
    }
}
