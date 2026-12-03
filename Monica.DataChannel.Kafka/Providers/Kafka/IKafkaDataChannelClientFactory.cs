using Monica.Kafka;
using Confluent.Kafka;

namespace Monica.DataChannel.Providers.Kafka;

/// <summary>Creates native Kafka clients at the external transport boundary.</summary>
/// <remarks>The endpoint owns and disposes every returned client. Factories must not share consumer instances.</remarks>
public interface IKafkaDataChannelClientFactory
{
    /// <summary>Creates one producer with explicit raw-byte serializers and an optional application partitioner.</summary>
    IProducer<byte[], byte[]> CreateProducer(ProducerConfig configuration, PartitionerDelegate? partitioner);
    /// <summary>Creates one consumer. Its callbacks execute only as part of the owner's native consumer calls.</summary>
    IConsumer<byte[], byte[]> CreateConsumer(ConsumerConfig configuration, KafkaConsumerCallbacks callbacks);
}

internal sealed class KafkaDataChannelClientFactory : IKafkaDataChannelClientFactory
{
    public IProducer<byte[], byte[]> CreateProducer(ProducerConfig configuration, PartitionerDelegate? partitioner)
    {
        var builder = new ProducerBuilder<byte[], byte[]>(configuration);
        if (partitioner is not null) builder.SetDefaultPartitioner(partitioner);
        return builder.Build();
    }

    public IConsumer<byte[], byte[]> CreateConsumer(ConsumerConfig configuration, KafkaConsumerCallbacks callbacks) =>
        new ConsumerBuilder<byte[], byte[]>(configuration)
            .SetErrorHandler((_, error) => callbacks.Error?.Invoke(error))
            .SetPartitionsAssignedHandler((_, partitions) => callbacks.Assigned(partitions))
            .SetPartitionsRevokedHandler((_, partitions) => callbacks.Revoked(partitions.Select(item => item.TopicPartition).ToArray()))
            .SetPartitionsLostHandler((_, partitions) => callbacks.Lost(partitions.Select(item => item.TopicPartition).ToArray()))
            .Build();
}
