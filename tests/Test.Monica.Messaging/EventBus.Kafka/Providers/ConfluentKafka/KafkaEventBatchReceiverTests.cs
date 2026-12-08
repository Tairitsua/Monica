using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Monica.Core.ApplicationRoles;
using Monica.EventBus.Kafka.Providers.ConfluentKafka;
using Monica.EventBus.Services.Support;
using Monica.Modules;
using Xunit;

namespace Test.Monica.EventBus.Kafka.Providers.ConfluentKafka;

public sealed class KafkaEventBatchReceiverTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task DeliverPrefixAsync_WhenRoleRefuses_ShouldPropagateWithoutRetryOrSplit(int count)
    {
        var records = Enumerable.Range(0, count).Select(n => Record(n)).ToArray();
        var attempts = 0;
        await Assert.ThrowsAsync<RoleUnavailableException>(() => KafkaEventBatchReceiver.DeliverPrefixAsync(records,
            _ => { attempts++; throw new RoleUnavailableException("sync"); }, Policy(3), Token));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task DeliverPrefixAsync_WhenSuffixFails_ShouldReturnSuccessfulPrefixThenExhaustSingleton()
    {
        var records = new[] { Record(20), Record(21), Record(22), Record(23) };
        var attempts = new List<long[]>();
        Task Handle(IReadOnlyList<ConsumeResult<byte[], byte[]>> slice)
        {
            attempts.Add(slice.Select(r => r.Offset.Value).ToArray());
            if (slice.Any(r => r.Offset == 22)) throw new InvalidDataException();
            return Task.CompletedTask;
        }
        var prefix = await KafkaEventBatchReceiver.DeliverPrefixAsync(records, Handle, Policy(), Token);
        Assert.Equal(2, prefix);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            KafkaEventBatchReceiver.DeliverPrefixAsync(records[prefix..], Handle, Policy(), Token));
        Assert.Equal(2, attempts.Count(a => a.SequenceEqual([22L])));
        Assert.DoesNotContain(attempts, a => a.SequenceEqual([23L]));
    }

    private static EventMessageRetryPolicy Policy(int retries = 1)
        => new(Options.Create(new ModuleEventBusOption { MessageRetryCount = retries }));

    private static ConsumeResult<byte[], byte[]> Record(long offset, int partition = 0) => new()
    {
        Topic = "batch-test", Partition = partition, Offset = offset,
        Message = new Message<byte[], byte[]>
        {
            Key = "key"u8.ToArray(), Value = "事件"u8.ToArray(), Headers = new Headers { { "id", [1, 2, 3] } }
        }
    };

}
