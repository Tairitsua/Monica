using Confluent.Kafka;
using Monica.Core.ApplicationRoles;
using Monica.EventBus.Services.Support;

namespace Monica.EventBus.Kafka.Providers.ConfluentKafka;

/// <summary>Runs one transaction for a partition batch. A failed transaction is bisected until its first successful prefix or exhausted singleton.</summary>
internal static class KafkaEventBatchReceiver
{
    internal static async Task<int> DeliverPrefixAsync(IReadOnlyList<ConsumeResult<byte[], byte[]>> records,
        Func<IReadOnlyList<ConsumeResult<byte[], byte[]>>, Task> handle, EventMessageRetryPolicy retryPolicy, CancellationToken token)
    {
        while (records.Count > 1)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await handle(records);
                return records.Count;
            }
            catch (Exception failure) when (failure is not RoleUnavailableException && !token.IsCancellationRequested)
            {
                records = records.Take(records.Count / 2).ToArray();
            }
        }
        token.ThrowIfCancellationRequested();
        await retryPolicy.ExecuteAsync(() => handle(records), token);
        return 1;
    }
}
