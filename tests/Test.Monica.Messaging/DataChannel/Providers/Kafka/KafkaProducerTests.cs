using Monica.Core.ObservableInstance.Models;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel;
using Monica.DataChannel.Providers.Kafka;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.DataChannel.Providers.Kafka;

public sealed class KafkaProducerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(null)]
    public async Task Output_ShouldPreserveBinaryEmptyAndTombstoneValues(bool? empty)
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        await using var application = await StartAsync(scenario, deadline.Token);
        byte[] bytes = [0, 128, 255];
        ReadOnlyMemory<byte>? payload = empty switch
        {
            true => ReadOnlyMemory<byte>.Empty,
            false => bytes.AsMemory(),
            null => (ReadOnlyMemory<byte>?)null
        };
        var expected = payload?.ToArray();
        var key = Encoding.UTF8.GetBytes("ordering:订单");
        await Writer(application).WriteAsync(new KafkaOutboundMessage(payload, key), deadline.Token);
        var record = Assert.Single(Assert.Single(scenario.Clients.Producers).Records);
        Assert.Equal(KafkaScenario.TOPIC, record.Topic);
        Assert.Equal(expected, record.Message.Value);
        Assert.Equal(key, record.Message.Key);
        Assert.Equal(Acks.All, scenario.Clients.ProducerConfiguration!.Acks);
        Assert.True(scenario.Clients.ProducerConfiguration.EnableIdempotence);
    }

    [Fact]
    public async Task Output_WhenSupplyingKeyAndHeaders_ShouldRetainRawNullDuplicateAndEmptyValues()
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        await using var application = await StartAsync(scenario, deadline.Token);
        byte[] key = [0, 255];
        byte[] header = [1, 128];
        var publication = new KafkaOutboundMessage("payload"u8.ToArray(), key,
            [new("same", null), new("same", []), new("same", header)]);
        await Writer(application).WriteAsync(publication, deadline.Token);
        header[0] = 99;

        var message = Assert.Single(Assert.Single(scenario.Clients.Producers).Records).Message;
        Assert.Equal(new byte[] { 0, 255 }, message.Key);
        Assert.Equal(["same", "same", "same"], message.Headers.Select(item => item.Key).ToArray());
        Assert.Null(message.Headers[0].GetValueBytes());
        Assert.Empty(message.Headers[1].GetValueBytes());
        Assert.Equal(new byte[] { 1, 128 }, message.Headers[2].GetValueBytes());

        await Writer(application).WriteAsync(publication with { Key = null }, deadline.Token);
        Assert.Null(Assert.Single(scenario.Clients.Producers).Records.Last().Message.Key);
    }

    [Fact]
    public async Task Output_WhenApplicationSuppliesPartitioner_ShouldPassTheExactDelegateAndSerializedKey()
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        PartitionerDelegate mapping = static (_, count, key, isNull) => new Partition(isNull ? 0 : key[0] % count);
        scenario.Options.Partitioner = mapping;
        await using var application = await StartAsync(scenario, deadline.Token);
        await Writer(application).WriteAsync(new KafkaOutboundMessage("payload"u8.ToArray(), "stable"u8.ToArray()), deadline.Token);

        Assert.Same(mapping, scenario.Clients.Partitioner);
        var record = Assert.Single(Assert.Single(scenario.Clients.Producers).Records);
        Assert.Equal((byte)'s' % 7, scenario.Clients.Partitioner!(record.Topic, 7, record.Message.Key, false).Value);
    }

    [Theory]
    [InlineData(PersistenceStatus.NotPersisted)]
    [InlineData(PersistenceStatus.PossiblyPersisted)]
    public async Task Output_WhenBrokerDoesNotConfirmPersistence_ShouldFailThePipeline(PersistenceStatus status)
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        scenario.Clients.Produce = (record, _) => Task.FromResult(new DeliveryResult<byte[], byte[]>
        {
            Topic = record.Topic, Partition = 0, Offset = 0, Message = record.Message, Status = status
        });
        await using var application = await StartAsync(scenario, deadline.Token);

        var result = await Writer(application).WriteWithOutcomeAsync(Payload, deadline.Token);
        Assert.IsType<IOException>(result.Error);
        Assert.Equal(ChannelWriteState.Indeterminate, result.State);
        var pipe = Channel(application).Pipe;
        Assert.Equal(1, application.Services.GetRequiredService<IExceptionMonitor>().Read(pipe.Id, pipe.InstanceId).Total);
        Assert.Single(Assert.Single(scenario.Clients.Producers).Records);
    }

    [Fact]
    public async Task Output_WhenCancellationRacesBrokerConfirmation_RetainsPersistenceEvidence()
    {
        using var deadline = Deadline();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var scenario = OutputScenario();
        scenario.Clients.Produce = (record, _) =>
        {
            cancel.Cancel();
            return Task.FromResult(new DeliveryResult<byte[], byte[]> { Message = record.Message, Status = PersistenceStatus.Persisted });
        };
        await using var application = await StartAsync(scenario, deadline.Token);
        var result = await Writer(application).WriteWithOutcomeAsync(Payload, cancel.Token);
        Assert.IsAssignableFrom<OperationCanceledException>(result.Error);
        Assert.Equal(ChannelWriteState.Completed, result.State);
        Assert.Single(Assert.Single(scenario.Clients.Producers).Records);
    }

    [Fact]
    public async Task Output_WhenNativeSendFails_ShouldPreserveTheFailureForTheCaller()
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        var failure = new IOException("Scripted broker connection failure.");
        scenario.Clients.Produce = (_, _) => Task.FromException<DeliveryResult<byte[], byte[]>>(failure);
        await using var application = await StartAsync(scenario, deadline.Token);

        var actual = await Assert.ThrowsAsync<IOException>(() => Writer(application).WriteAsync(Payload, deadline.Token).AsTask());

        Assert.Same(failure, actual);
        Assert.Single(Assert.Single(scenario.Clients.Producers).Records);
    }

    [Fact]
    public async Task Output_WhenCallerCancelsPendingDelivery_ShouldPropagateCancellationWithoutRetry()
    {
        using var deadline = Deadline();
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var scenario = OutputScenario();
        var entered = Signal();
        scenario.Clients.Produce = async (_, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("Canceled producer work cannot complete.");
        };
        await using var application = await StartAsync(scenario, deadline.Token);
        var send = Writer(application).WriteAsync(Payload, canceled.Token).AsTask();
        await entered.Task.WaitAsync(deadline.Token);
        canceled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);

        Assert.Single(Assert.Single(scenario.Clients.Producers).Records);
    }

    [Fact]
    public async Task Output_WhenPayloadIsAnObject_ShouldRejectImplicitToStringSerialization()
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        await using var application = await StartAsync(scenario, deadline.Token);

        Assert.Throws<InvalidOperationException>(() =>
            application.Services.GetRequiredService<IDataChannelManager>().GetWriter<object>(KafkaScenario.CHANNEL_ID));

        Assert.Empty(Assert.Single(scenario.Clients.Producers).Records);
    }

    [Fact]
    public async Task Configuration_WhenSaslAndTlsAreSelected_ShouldPreserveSecretsOnlyAtTheNativeBoundary()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        var options = scenario.Options;
        scenario.Flow = ChannelFlow.Duplex;
        options.SecurityProtocol = SecurityProtocol.SaslSsl;
        options.SaslMechanism = SaslMechanism.ScramSha256;
        options.Username = "exact-user";
        options.Password = "  exact password  ";
        options.SslCaLocation = "test-ca.pem";
        options.ClientId = "diagnostic-client";
        options.ConsumerGroupId = "stable-logical-owner";
        options.ConsumerMaxPollInterval = TimeSpan.FromSeconds(23);
        options.ConsumerSessionTimeout = TimeSpan.FromSeconds(7);
        options.ConsumerFetchMessageMaxBytes = 2 * 1024 * 1024;
        options.ConsumerFetchMaxBytes = 3 * 1024 * 1024;
        options.ConsumerReceiveMessageMaxBytes = 6 * 1024 * 1024;
        options.ConsumerQueuedMaxMessagesKbytes = 8192;
        options.ProducerMessageMaxBytes = 5 * 1024 * 1024;
        options.ProducerDeliveryTimeout = TimeSpan.FromSeconds(17);
        await using var application = await StartAsync(scenario, deadline.Token);
        await scenario.Signal.UntilAsync(() => scenario.Clients.Consumers.Count == 1, deadline.Token);

        var consumer = scenario.Clients.ConsumerConfiguration!;
        Assert.False(consumer.EnableAutoCommit);
        Assert.False(consumer.EnableAutoOffsetStore);
        Assert.Equal(AutoOffsetReset.Error, consumer.AutoOffsetReset);
        Assert.Equal("stable-logical-owner", consumer.GroupId);
        Assert.Equal(23000, consumer.MaxPollIntervalMs);
        Assert.Equal(7000, consumer.SessionTimeoutMs);
        Assert.Equal(2 * 1024 * 1024, consumer.MaxPartitionFetchBytes);
        Assert.Equal(3 * 1024 * 1024, consumer.FetchMaxBytes);
        Assert.Equal(6 * 1024 * 1024, consumer.ReceiveMessageMaxBytes);
        Assert.Equal(8192, consumer.QueuedMaxMessagesKbytes);
        var producer = scenario.Clients.ProducerConfiguration!;
        Assert.Equal(5 * 1024 * 1024, producer.MessageMaxBytes);
        Assert.Equal(17000, producer.MessageTimeoutMs);
        foreach (var client in new ClientConfig[] { consumer, producer })
        {
            Assert.Equal("diagnostic-client", client.ClientId);
            Assert.Equal(SecurityProtocol.SaslSsl, client.SecurityProtocol);
            Assert.Equal(SaslMechanism.ScramSha256, client.SaslMechanism);
            Assert.Equal("exact-user", client.SaslUsername);
            Assert.Equal("  exact password  ", client.SaslPassword);
            Assert.Equal("test-ca.pem", client.SslCaLocation);
        }
        var evidence = JsonSerializer.Serialize((object)Assert.IsType<KafkaEndpoint>(Channel(application).Pipe.PeerEndpoint).GetStatus());
        Assert.DoesNotContain("exact-user", evidence);
        Assert.DoesNotContain("exact password", evidence);
        Assert.DoesNotContain("Username", evidence);
        Assert.DoesNotContain("Password", evidence);
        Assert.Contains("stable-logical-owner", evidence);
    }

    [Fact]
    public async Task Shutdown_WhenPublicationIsPending_ShouldDrainItBeforeDisposingProducer()
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        var entered = Signal();
        var release = Signal();
        var cancelled = Signal();
        scenario.Clients.Produce = async (record, token) =>
        {
            // A native send may still settle after the delivery token is cancelled.
            using var registration = token.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            await release.Task.WaitAsync(deadline.Token);
            return new DeliveryResult<byte[], byte[]> { Message = record.Message, Status = PersistenceStatus.Persisted };
        };
        var application = await StartAsync(scenario, deadline.Token);
        try
        {
            var producer = Assert.Single(scenario.Clients.Producers);
            var send = Writer(application).WriteWithOutcomeAsync(Payload, deadline.Token).AsTask();
            await entered.Task.WaitAsync(deadline.Token);
            var stop = application.DisposeAsync().AsTask();
            await cancelled.Task.WaitAsync(deadline.Token);
            Assert.False(stop.IsCompleted);
            Assert.Equal(0, producer.DisposeCalls);
            release.TrySetResult();
            var result = await send.WaitAsync(deadline.Token);
            Assert.IsAssignableFrom<OperationCanceledException>(result.Error);
            Assert.Equal(ChannelWriteState.Completed, result.State);
            await stop.WaitAsync(deadline.Token);
            Assert.Equal(1, producer.DisposeCalls);
        }
        finally { release.TrySetResult(); await application.DisposeAsync(); }
    }

    [Fact]
    public async Task Shutdown_WhenNativeFlushLeavesOutstandingMessages_ShouldDisposeProducerAndReportFailure()
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        scenario.Clients.Flush = () => 1;
        await using var application = await StartAsync(scenario, deadline.Token);
        var producer = Assert.Single(scenario.Clients.Producers);

        var failure = await Assert.ThrowsAsync<AggregateException>(() => Assert.IsType<KafkaEndpoint>(Channel(application).Pipe.PeerEndpoint).DisposeAsync(deadline.Token));

        Assert.IsType<TimeoutException>(Assert.Single(failure.InnerExceptions));
        Assert.Equal(1, producer.DisposeCalls);
    }

    [Fact]
    public async Task Reinitialize_WhenNativeReleaseFails_ShouldRejectReplacementEvenIfRepeatedDisposeWouldSucceed()
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var producer = Assert.Single(scenario.Clients.Producers);
        var releaseFailure = new IOException("Native handle release failed.");
        producer.OnDispose = () => throw releaseFailure;

        var failure = await Assert.ThrowsAsync<AggregateException>(() => channel.ReInitialize(deadline.Token));
        Assert.Contains(releaseFailure, failure.Flatten().InnerExceptions);
        Assert.Contains("Restart the host", channel.Pipe.CaptureInitializationState().Error);
        producer.OnDispose = null;
        await Assert.ThrowsAsync<AggregateException>(() => channel.ReInitialize(deadline.Token));
        Assert.Single(scenario.Clients.Producers);
        Assert.Equal(1, producer.DisposeCalls);
        Assert.False(channel.Pipe.IsInitialized);
    }

    [Fact]
    public async Task Reinitialize_WhenFlushFailsButReleaseSucceeds_ShouldReportTheFailureThenAllowReplacement()
    {
        using var deadline = Deadline();
        var scenario = OutputScenario();
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var producer = Assert.Single(scenario.Clients.Producers);
        scenario.Clients.Flush = () => 1;

        var failure = await Assert.ThrowsAsync<AggregateException>(() => channel.ReInitialize(deadline.Token));
        Assert.IsType<TimeoutException>(Assert.Single(failure.Flatten().InnerExceptions));
        Assert.Equal(1, producer.DisposeCalls);
        Assert.Single(scenario.Clients.Producers);
        scenario.Clients.Flush = null;
        await channel.ReInitialize(deadline.Token);
        Assert.True(channel.Pipe.IsInitialized);
        Assert.Equal(1, producer.DisposeCalls);
        Assert.Equal(2, scenario.Clients.Producers.Count);
    }

    private static KafkaOutboundMessage Payload => new("payload"u8.ToArray());

    private static IChannelWriter<KafkaOutboundMessage> Writer(MonicaTestApplication application) =>
        application.Services.GetRequiredService<IDataChannelManager>().GetWriter<KafkaOutboundMessage>(KafkaScenario.CHANNEL_ID);

    [Fact]
    public void Options_WhenAutoCommitOrUnknownSecurityIsSelected_ShouldRejectUnsafeConfiguration()
    {
        var scenario = OutputScenario();
        scenario.Options.EnableAutoCommit = true;
        Assert.Throws<ArgumentException>(() => scenario.Options.ForFlow(ConnectionDirection.Input));
        scenario.Options.EnableAutoCommit = false;
        scenario.Options.SecurityProtocol = (SecurityProtocol)9876;
        Assert.Throws<ArgumentException>(() => scenario.Options.ForFlow(ConnectionDirection.Input));
    }

    private static KafkaScenario OutputScenario()
    {
        var scenario = new KafkaScenario();
        scenario.Flow = ChannelFlow.LocalToPeer;
        return scenario;
    }
    private static async Task<MonicaTestApplication> StartAsync(KafkaScenario scenario, CancellationToken cancellationToken)
    {
        var application = await new KafkaTestApplicationFactory(scenario).CreateAsync(cancellationToken: cancellationToken);
        await scenario.Signal.UntilAsync(() => scenario.Clients.Producers.Count == 1, cancellationToken);
        return application;
    }
    private static global::Monica.DataChannel.DataChannel Channel(MonicaTestApplication application) =>
        application.Services.GetRequiredService<IDataChannelManager>().Fetch(KafkaScenario.CHANNEL_ID)!;
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }
}
