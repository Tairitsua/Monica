using NSubstitute;
using System.Text;
using AwesomeAssertions;
using Confluent.Kafka;
using Monica.Modules;
using Monica.Kafka;
using Monica.EventBus.Kafka.Providers.ConfluentKafka;
using Monica.EventBus.Models;
using Xunit;

namespace Test.Monica.EventBus.Kafka.Providers.ConfluentKafka;

public class KafkaEventBusSubscriptionHostedServiceTests
{
    [Theory]
    [InlineData(KafkaConsumerState.Starting, false, 0, TopicSubscriptionRuntimeState.Subscribing)]
    [InlineData(KafkaConsumerState.Polling, false, 0, TopicSubscriptionRuntimeState.Healthy)]
    [InlineData(KafkaConsumerState.Polling, true, 0, TopicSubscriptionRuntimeState.Subscribing)]
    [InlineData(KafkaConsumerState.Polling, true, 1, TopicSubscriptionRuntimeState.Healthy)]
    [InlineData(KafkaConsumerState.Blocked, true, 1, TopicSubscriptionRuntimeState.Blocked)]
    [InlineData(KafkaConsumerState.Retrying, true, 1, TopicSubscriptionRuntimeState.Recovering)]
    [InlineData(KafkaConsumerState.Recovering, false, 1, TopicSubscriptionRuntimeState.Recovering)]
    [InlineData(KafkaConsumerState.Failed, false, 0, TopicSubscriptionRuntimeState.Failed)]
    public void RuntimeState_RequiresAssignmentAndDistinguishesIntervention(KafkaConsumerState state, bool instance,
        int assigned, TopicSubscriptionRuntimeState expected)
    {
        var snapshot = new KafkaConsumerSnapshot(state, assigned, 0, 0, 0, 0, 0, 0, []);
        Assert.Equal(expected, KafkaEventBusSubscriptionHostedService.GetRuntimeState(snapshot, instance));
    }

    [Fact]
    public void ResolveInstancePositions_MissingOrInvalidOffsetsCannotOpenAdmission()
    {
        var client = Substitute.For<IConsumer<byte[], byte[]>>();
        var partition = new TopicPartition("events", 0);
        var timeout = TimeSpan.FromSeconds(1);
        client.Committed(Arg.Any<IEnumerable<TopicPartition>>(), timeout).Returns([]);
        Assert.Throws<InvalidOperationException>(() =>
            KafkaEventBusSubscriptionHostedService.ResolveInstancePositions(client, [partition], timeout));
        client.Committed(Arg.Any<IEnumerable<TopicPartition>>(), timeout).Returns([new(partition, Offset.Unset)]);
        client.QueryWatermarkOffsets(partition, timeout).Returns(new WatermarkOffsets(Offset.Unset, Offset.Unset));
        Assert.Throws<InvalidOperationException>(() =>
            KafkaEventBusSubscriptionHostedService.ResolveInstancePositions(client, [partition], timeout));
        client.DidNotReceive().Commit(Arg.Any<IEnumerable<TopicPartitionOffset>>());
    }

    [Fact]
    public void ResolveInstancePositions_WhenOnlyOnePartitionIsNew_ShouldPersistOnlyItsInitialTail()
    {
        var client = Substitute.For<IConsumer<byte[], byte[]>>();
        var previous = new TopicPartition("events", 0);
        var fresh = new TopicPartition("events", 1);
        var timeout = TimeSpan.FromSeconds(1);
        client.Committed(Arg.Any<IEnumerable<TopicPartition>>(), timeout)
            .Returns([new(previous, 7), new(fresh, Offset.Unset)]);
        client.QueryWatermarkOffsets(fresh, timeout).Returns(new WatermarkOffsets(0, 19));

        var positions = KafkaEventBusSubscriptionHostedService.ResolveInstancePositions(client, [previous, fresh], timeout);

        Assert.Equal([7L, 19L], positions.Select(p => p.Offset.Value));
        client.DidNotReceive().QueryWatermarkOffsets(previous, timeout);
        client.Received(1).Commit(Arg.Is<IEnumerable<TopicPartitionOffset>>(items =>
            items.SequenceEqual(new[] { new TopicPartitionOffset(fresh, 19) })));
    }

    [Fact]
    public void CreateReceivedMessage_WhenNativeHeadersExist_ShouldPreserveDeliveryIdentityAndPayload()
    {
        var record = CreateRecord();
        record.Message.Headers.Add("traceparent", Encoding.UTF8.GetBytes("original-parent"));
        record.Message.Headers.Add("tracestate", Encoding.UTF8.GetBytes("original-state"));

        var message = KafkaEventBusSubscriptionHostedService.CreateReceivedMessage(record, "audit");

        message.Metadata.MessageId.Should().Be("stable-id");
        message.Metadata.Source.Should().Be("stable-source");
        message.Metadata.EventName.Should().Be("orders.created");
        message.Metadata.TopicName.Should().Be("orders");
        message.Metadata.ServiceKey.Should().Be("audit");
        message.Metadata.TraceParent.Should().Be("original-parent");
        message.Metadata.TraceState.Should().Be("original-state");
        message.Metadata.TransportKey.Should().Be("order-17");
        message.Body.ToArray().Should().Equal(record.Message.Value);
    }

    [Theory]
    [InlineData("monica-message-id")]
    [InlineData("monica-source")]
    [InlineData("monica-event-name")]
    public void CreateReceivedMessage_WhenRequiredHeaderIsMissing_ShouldRejectBeforeDispatch(string missingHeader)
    {
        var record = CreateRecord();
        record.Message.Headers.Remove(missingHeader);

        Action read = () => KafkaEventBusSubscriptionHostedService.CreateReceivedMessage(record, null);

        read.Should().Throw<KafkaEventBusSubscriptionHostedService.KafkaNativeEnvelopeException>().WithMessage($"*'{missingHeader}'*");
    }

    [Theory]
    [InlineData(0, 64, 250)]
    [InlineData(4, 0, 250)]
    [InlineData(4, 64, 0)]
    public void ConsumerSettings_RejectInvalidConcurrencyAndCommitLimits(int concurrency, int size, int intervalMs)
    {
        var options = new ModuleEventBusKafkaOption
        {
            MaxConcurrentPartitions = concurrency, CommitBatchSize = size, CommitInterval = TimeSpan.FromMilliseconds(intervalMs)
        };
        Assert.Throws<ArgumentOutOfRangeException>(options.ValidateConsumerSettings);
    }

    [Fact]
    public void ResolveFailurePolicy_SelectsExactGroupAndPreservesSingleAndBatchDefaults()
    {
        var options = new ModuleEventBusKafkaOption
        {
            SubscriptionFailurePolicies = [new("changes", KafkaFailureAction.DeadLetter, "audit", "secondary", "changes-dlq")]
        };
        options.ValidateConsumerSettings();
        Assert.Equal("changes-dlq", options.ResolveFailurePolicy("changes", "audit", "secondary", true).DeadLetterTopic);
        Assert.Equal(KafkaFailureAction.Block, options.ResolveFailurePolicy("changes", "audit", "another", true).Action);
        Assert.Equal(KafkaFailureAction.LogAndSkip, options.ResolveFailurePolicy("changes", null, "secondary", false).Action);
        options.SubscriptionFailurePolicies.Add(new("changes", KafkaFailureAction.LogAndSkip, "audit", "secondary"));
        Assert.Throws<ArgumentException>(options.ValidateConsumerSettings);
        options.SubscriptionFailurePolicies = [new("changes", KafkaFailureAction.DeadLetter, DeadLetterTopic: "changes")];
        Assert.Throws<ArgumentException>(options.ValidateConsumerSettings);
    }

    [Fact]
    public async Task TopicConsumerRegistry_WhenSameTopicHasDifferentOwners_ShouldRetainIndependentConsumers()
    {
        var registry = new KafkaEventBusSubscriptionHostedService.TopicConsumerRegistry();
        var first = CreateConsumer(_ => { }, "orders");
        var second = CreateConsumer(_ => { }, "notifications");

        registry.TryAddAndStart(first).Should().BeTrue();
        registry.TryAddAndStart(second).Should().BeTrue();
        registry.Remove("orders", "orders").Should().BeSameAs(first);
        var remaining = registry.Drain();
        remaining.Should().ContainSingle().Which.Should().BeSameAs(second);

        await first.StopAsync();
        await second.StopAsync();
    }

    [Fact]
    public async Task TopicConsumerTryStart_WhenStopWasRequestedFirst_ShouldNotRunConsumer()
    {
        var executionCount = 0;
        var consumer = CreateConsumer(_ =>
        {
            Interlocked.Increment(ref executionCount);
        });

        await consumer.StopAsync().WaitAsync(TestContext.Current.CancellationToken);
        var started = consumer.TryStart();

        started.Should().BeFalse();
        Volatile.Read(ref executionCount).Should().Be(0);
    }

    [Fact]
    public async Task TopicConsumerDrain_WhenWorkIsInFlight_ShouldCloseAdmissionAndWaitWithoutCancelling()
    {
        var token = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = new KafkaEventBusSubscriptionHostedService.TopicConsumer("orders", token, async current =>
        {
            entered.SetResult();
            await current.DrainRequested;
            await release.Task.WaitAsync(current.CancellationToken);
        });
        Assert.True(consumer.TryStart());
        await entered.Task.WaitAsync(token);
        var draining = consumer.DrainAsync();
        try
        {
            Assert.True(consumer.AdmissionClosed);
            Assert.False(consumer.CancellationToken.IsCancellationRequested);
            Assert.False(draining.IsCompleted);
        }
        finally { release.SetResult(); }
        await draining.WaitAsync(token);
    }

    [Fact]
    public async Task TopicConsumerStopAsync_WhenConsumerIsRunning_ShouldCancelAwaitAndShareShutdown()
    {
        var consumerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseConsumer = new ManualResetEventSlim();
        var executionCount = 0;
        var consumer = CreateConsumer(activeConsumer =>
        {
            using var registration = activeConsumer.CancellationToken.Register(
                () => cancellationObserved.TrySetResult());
            Interlocked.Increment(ref executionCount);
            consumerStarted.TrySetResult();
            if (!releaseConsumer.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        });

        consumer.TryStart().Should().BeTrue();
        await consumerStarted.Task.WaitAsync(TestContext.Current.CancellationToken);

        var stopTask = consumer.StopAsync();
        var repeatedStopTask = consumer.StopAsync();
        await cancellationObserved.Task.WaitAsync(TestContext.Current.CancellationToken);
        var stoppedBeforeConsumerCompleted = stopTask.IsCompleted;

        releaseConsumer.Set();
        await stopTask.WaitAsync(TestContext.Current.CancellationToken);

        repeatedStopTask.Should().BeSameAs(stopTask);
        stoppedBeforeConsumerCompleted.Should().BeFalse();
        Volatile.Read(ref executionCount).Should().Be(1);
    }

    [Fact]
    public async Task TopicConsumerRegistryStopAccepting_WhenShutdownRacesWithCreation_ShouldOwnEveryConsumer()
    {
        var consumerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registry = new KafkaEventBusSubscriptionHostedService.TopicConsumerRegistry();
        var activeConsumer = CreateConsumer(consumer =>
        {
            consumerStarted.TrySetResult();
            if (!consumer.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        });

        registry.TryAddAndStart(activeConsumer).Should().BeTrue();
        await consumerStarted.Task.WaitAsync(TestContext.Current.CancellationToken);

        registry.StopAccepting();
        var drainedConsumers = registry.Drain();
        var lateConsumer = CreateConsumer(_ => { });
        registry.TryAddAndStart(lateConsumer).Should().BeFalse();

        await lateConsumer.StopAsync().WaitAsync(TestContext.Current.CancellationToken);
        foreach (var consumer in drainedConsumers)
        {
            await consumer.StopAsync().WaitAsync(TestContext.Current.CancellationToken);
        }

        drainedConsumers.Should().ContainSingle().Which.Should().BeSameAs(activeConsumer);
        registry.Drain().Should().BeEmpty();
    }

    private static KafkaEventBusSubscriptionHostedService.TopicConsumer CreateConsumer(
        Action<KafkaEventBusSubscriptionHostedService.TopicConsumer> consume,
        string? workloadOwner = null)
    {
        return new KafkaEventBusSubscriptionHostedService.TopicConsumer(
            "orders",
            CancellationToken.None,
            current => { consume(current); return Task.CompletedTask; },
            workloadOwner);
    }

    private static ConsumeResult<byte[], byte[]> CreateRecord()
        => new()
        {
            Topic = "orders",
            Partition = 0,
            Offset = 17,
            Message = new Message<byte[], byte[]>
            {
                Key = "order-17"u8.ToArray(),
                Value = "{\"orderId\":17}"u8.ToArray(),
                Headers = new Headers
                {
                    { "monica-message-id", Encoding.UTF8.GetBytes("stable-id") },
                    { "monica-source", Encoding.UTF8.GetBytes("stable-source") },
                    { "monica-event-name", Encoding.UTF8.GetBytes("orders.created") }
                }
            }
        };
}
