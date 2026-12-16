using AwesomeAssertions;
using Monica.Kafka.UI.UIEventBusKafka.Support;
using Xunit;

namespace Test.Monica.Kafka.UI.UIEventBusKafka.Support;

public sealed class KafkaTopicValuesTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("--")]
    [InlineData("12e")]
    [InlineData("1e3")]
    [InlineData("1,000")]
    [InlineData("1.5")]
    [InlineData("9223372036854775808")]
    public void InvalidNumbers_ShouldNotBecomeDefaults(string draft)
    {
        KafkaTopicValues.TryPartitions(draft, 0, out _).Should().BeFalse();
        KafkaTopicValues.TryReplicationFactor(draft, out _).Should().BeFalse();
        KafkaTopicValues.TryRetention(draft, out _).Should().BeFalse();
    }

    [Fact]
    public void PartitionCount_ShouldRequireAnIncreaseWithinTheBrokerRange()
    {
        KafkaTopicValues.TryPartitions("1", 0, out var count).Should().BeTrue();
        count.Should().Be(1);
        KafkaTopicValues.TryPartitions("1", 1, out _).Should().BeFalse();
        KafkaTopicValues.TryPartitions("2", 1, out _).Should().BeTrue();
        KafkaTopicValues.TryPartitions("2147483647", int.MaxValue - 1, out _).Should().BeTrue();
        KafkaTopicValues.TryPartitions("2147483648", int.MaxValue, out _).Should().BeFalse();
    }

    [Fact]
    public void ReplicationAndRetention_ShouldRetainTheirExactIntegerWidths()
    {
        KafkaTopicValues.TryReplicationFactor("32767", out var factor).Should().BeTrue();
        factor.Should().Be(short.MaxValue);
        KafkaTopicValues.TryReplicationFactor("32768", out _).Should().BeFalse();
        KafkaTopicValues.TryRetention("9223372036854775807", out var milliseconds).Should().BeTrue();
        milliseconds.Should().Be(long.MaxValue);
    }
}
