using Confluent.Kafka;

namespace Monica.Kafka;

/// <summary>Consumer ownership callbacks supplied by the endpoint's poll owner.</summary>
/// <remarks>Factory implementations invoke these synchronously from consumer polling; never from worker tasks.</remarks>
public sealed record KafkaConsumerCallbacks(
    Action<IReadOnlyList<TopicPartition>> Assigned,
    Action<IReadOnlyList<TopicPartition>> Revoked,
    Action<IReadOnlyList<TopicPartition>> Lost)
{
    /// <summary>Reports native connection errors synchronously from polling, without calling the consumer.</summary>
    public Action<Error>? Error { get; init; }
}
