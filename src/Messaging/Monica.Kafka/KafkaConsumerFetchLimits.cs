using Confluent.Kafka;

namespace Monica.Kafka;

/// <summary>Native fetch targets and optional response ceiling for subscribed consumers.</summary>
public static class KafkaConsumerFetchLimits
{
    /// <summary>Sets the per-partition and total fetch targets in bytes. A null response ceiling lets the native
    /// client derive its default. A larger ceiling can admit an oversized first batch with smaller routine fetches.</summary>
    public static void ConfigureFetchLimits(this ConsumerConfig config, int partitionBytes, int fetchBytes, int? receiveBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(partitionBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fetchBytes, 1);
        if (receiveBytes is { } ceiling && (ceiling < 1000 || ceiling < (long)fetchBytes + 512))
            throw new ArgumentOutOfRangeException(nameof(receiveBytes), "The response ceiling must allow at least 1000 bytes and the fetch target plus 512 bytes.");
        config.MaxPartitionFetchBytes = partitionBytes;
        config.FetchMaxBytes = fetchBytes;
        config.ReceiveMessageMaxBytes = receiveBytes;
    }
}
