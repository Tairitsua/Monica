using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.ApplicationRoles;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Providers.Kafka;
using Monica.Testing.Hosting;
using Monica.Kafka;
using Xunit;

namespace Test.Monica.DataChannel.Providers.Kafka;

public sealed class KafkaConsumerTests
{
    [Theory]
    [InlineData(KafkaFailureAction.LogAndSkip)]
    [InlineData(KafkaFailureAction.DeadLetter)]
    public async Task Input_WhenRoleQuarantinesDuringProcessing_ShouldPreserveUnsettledOffset(KafkaFailureAction action)
    {
        using var deadline = Deadline();
        var roles = new ChannelRole();
        var scenario = new KafkaScenario { RoleHealth = roles };
        scenario.Options.ProcessingMaxAttempts = 1;
        scenario.Options.ProcessingFailureAction = action;
        if (action == KafkaFailureAction.DeadLetter) scenario.Options.DeadLetterTopic = "failures";
        var finish = Signal();
        scenario.Receive = context => finish.Task.WaitAsync(context.CancellationToken);
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0, 1);
        consumer.Enqueue(KafkaScenario.Record(0, 7));
        await scenario.Signal.UntilAsync(() => !scenario.Deliveries.IsEmpty, deadline.Token);
        roles.Faulted = true;
        finish.SetException(new InvalidOperationException("Delivery did not settle."));
        consumer.Enqueue(KafkaScenario.Record(1, 8));
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).BlockedPartitions.Count == 1, deadline.Token);
        var polling = consumer.Polls;
        await scenario.Signal.UntilAsync(() => consumer.Polls >= polling + 3, deadline.Token);
        Assert.Single(scenario.Deliveries);
        Assert.Empty(consumer.Commits);
        Assert.All(scenario.Clients.Producers, producer => Assert.Empty(producer.Records));
        Assert.Equal(0, KafkaScenario.Snapshot(channel).DeadLetteredMessages);
        Assert.Equal(0, KafkaScenario.Snapshot(channel).SkippedMessages);
    }

    [Fact]
    public async Task TypedInput_ConfirmsFilteredEmptyValueButBlocksRejectedTombstone()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.ProcessingMaxAttempts = 1;
        scenario.Options.CommitBatchSize = 1;
        scenario.RegisterTyped = registrar => registrar.Add(new ChannelOptions
        {
            Id = KafkaScenario.CHANNEL_ID, Local = new ApplicationEndpoint<TypedReceiver>(), Peer = scenario.Options,
            Flow = ChannelFlow.PeerToLocal, ToLocalMiddleware = [Middleware.Use<EmptyValueFilter>()]
        });
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 20, ""), KafkaScenario.Record(0, 21, "valid"), KafkaScenario.Record(0, 22, null));
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).BlockedPartitions.Count == 1, deadline.Token);
        var status = KafkaScenario.Snapshot(channel);
        Assert.Equal(1, status.FilteredMessages);
        Assert.Equal(1, status.ProcessedMessages);
        Assert.Equal(2, status.CommittedMessages);
        Assert.Equal(0, status.SkippedMessages);
        Assert.Equal(22, Assert.Single(status.BlockedPartitions).Offset);
    }

    private sealed class TypedReceiver : IChannelReceiver<KafkaInboundMessage>
    {
        public ValueTask ReceiveAsync(KafkaInboundMessage message, ChannelContext context, CancellationToken token) =>
            message.Value is null ? throw new InvalidDataException("Tombstone rejected.") : ValueTask.CompletedTask;
    }

    private sealed class EmptyValueFilter : IChannelFilter<KafkaInboundMessage>
    {
        public ValueTask<FilterResult> EvaluateAsync(KafkaInboundMessage message, ChannelContext context, CancellationToken token) =>
            ValueTask.FromResult(message.Value is { IsEmpty: true } ? FilterResult.Filtered("empty") : FilterResult.Continue);
    }

    private sealed class ChannelRole : IRoleHealthStateProvider
    {
        internal volatile bool Faulted;
        public bool IsRoleFaulted(string roleId) => Faulted;
        public string? GetRoleId(Type implementationType, Type? registrationOwner = null) => "connector";
        public RoleHealthSnapshot GetSnapshot(bool includeCandidateValidation = false) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Batch_WhenPerRecordConfirmationIsRequired_ShouldHoldTheNextDeliveryThroughCommitRetries()
    {
        using var deadline = Deadline();
        var signal = new KafkaStateSignal();
        var delivered = new System.Collections.Concurrent.ConcurrentQueue<long[]>();
        ScriptedKafkaConsumer? member = null;
        var engine = new KafkaConsumerEngine(new(KafkaScenario.TOPIC, "strict")
        {
            Batch = new(4, 4096, TimeSpan.FromMilliseconds(20)),
            CommitBatchSize = 1,
            RetryDelay = TimeSpan.FromMilliseconds(10)
        }, callbacks =>
        {
            member = new(callbacks, signal) { CommitFailuresRemaining = int.MaxValue };
            member.Assign(0);
            member.Enqueue(KafkaScenario.Record(0, 20), KafkaScenario.Record(0, 21), KafkaScenario.Record(0, 22));
            return member.Client;
        }, null, (records, _) =>
        {
            delivered.Enqueue(records.Select(record => record.Offset.Value).ToArray());
            return Task.FromResult(records.Count);
        }, () => false, (_, _) => { }, _ => { });
        try
        {
            await engine.StartAsync(deadline.Token);
            await signal.UntilAsync(() => member!.CommitAttempts.Count >= 2, deadline.Token);
            Assert.Equal([20L], Assert.Single(delivered));
            Assert.All(member!.CommitAttempts, attempt => Assert.Equal(21, attempt.Offset.Value));
            Interlocked.Exchange(ref member.CommitFailuresRemaining, 0);
            await signal.UntilAsync(() => member.Commits.Count == 3, deadline.Token);
            Assert.Equal([20L, 21L, 22L], delivered.Select(offsets => Assert.Single(offsets)));
            Assert.Equal([21L, 22L, 23L], member.Commits.Select(commit => commit.Offset.Value));
        }
        finally { await engine.StopAsync(); }
    }

    [Fact]
    public async Task Batch_WhenIdlePeerCatchesUp_ShouldPreserveHotPrefetchUntilPeerHasNewWork()
    {
        using var deadline = Deadline();
        var signal = new KafkaStateSignal();
        var releaseFirst = Signal();
        var releaseSecond = Signal();
        var coldCaughtUp = Signal();
        var readCache = Signal();
        var high = 1;
        ScriptedKafkaConsumer? member = null;
        var engine = new KafkaConsumerEngine(new(KafkaScenario.TOPIC, "skew")
        {
            MaxConcurrentPartitions = 2, MaxBufferedMessages = 12,
            Batch = new(6, 4096, TimeSpan.Zero)
        }, callbacks =>
        {
            member = new(callbacks, signal)
            {
                CachedWatermarks = _ =>
                {
                    readCache.TrySetResult();
                    return new WatermarkOffsets(0, Volatile.Read(ref high));
                }
            };
            member.Assign(0, 1);
            member.Enqueue(Enumerable.Range(0, 12).Select(offset => KafkaScenario.Record(0, offset)).ToArray());
            member.Enqueue(KafkaScenario.Record(1, 0));
            return member.Client;
        }, null, async (records, token) =>
        {
            if (records[0].Partition.Value == 0)
                await (records[0].Offset.Value == 0 ? releaseFirst : releaseSecond).Task.WaitAsync(token);
            else if (records[0].Offset.Value == 1)
                coldCaughtUp.TrySetResult();
            return records.Count;
        }, () => false, (_, _) => { }, _ => { });
        try
        {
            await engine.StartAsync(deadline.Token);
            await signal.UntilAsync(() => member!.Commits.Any(offset => offset.Partition.Value == 1), deadline.Token);
            Assert.True(member!.IsPaused(0));
            releaseFirst.TrySetResult();
            await readCache.Task.WaitAsync(deadline.Token);
            await signal.UntilAsync(() => member.Calls.Any(call => call.Method == "Resume"), deadline.Token);
            Assert.Single(member.Calls, call => call.Method == "Pause");
            Volatile.Write(ref high, 2);
            member.Enqueue(KafkaScenario.Record(1, 1));
            await coldCaughtUp.Task.WaitAsync(deadline.Token);
            Assert.False(releaseSecond.Task.IsCompleted);
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
            await engine.StopAsync();
        }
    }

    [Fact]
    public async Task Batch_WhenSuffixIsBlockedAndCommitRetries_ShouldOnlyAdvanceTheOwnedPrefix()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var signal = new KafkaStateSignal();
        var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = new System.Collections.Concurrent.ConcurrentQueue<long>();
        ScriptedKafkaConsumer? member = null;
        var engine = new KafkaConsumerEngine(new(KafkaScenario.TOPIC, "prefix")
        {
            Batch = new(4, 4096, TimeSpan.FromMilliseconds(20)), ProcessingMaxAttempts = 1,
            CommitInterval = TimeSpan.FromMilliseconds(10), RetryDelay = TimeSpan.FromMilliseconds(10)
        }, callbacks =>
        {
            member = new(callbacks, signal) { CommitFailuresRemaining = 1 };
            member.Assign(0);
            member.Enqueue(Enumerable.Range(20, 4).Select(offset => new ConsumeResult<byte[], byte[]>
            {
                Topic = KafkaScenario.TOPIC, Partition = 0, Offset = offset,
                Message = new() { Value = [1] }
            }).ToArray());
            return member.Client;
        }, null, (records, _) =>
        {
            starts.Enqueue(records[0].Offset.Value);
            if (records[0].Offset.Value == 20 && records.Count == 4) return Task.FromResult(2);
            throw new InvalidDataException("Blocked suffix");
        }, () => false, (_, _) => { }, _ => { }, reportConfirmed: count =>
        {
            if (count == 2) confirmed.TrySetResult();
        });
        try
        {
            await engine.StartAsync(deadline.Token);
            await confirmed.Task.WaitAsync(deadline.Token);
            await signal.UntilAsync(() => engine.Snapshot.BlockedPartitions.Count == 1, deadline.Token);
            Assert.Equal([20L, 22L], starts);
            Assert.All(member!.CommitAttempts, item => Assert.Equal(22, item.Offset.Value));
            Assert.Equal(22, Assert.Single(engine.Snapshot.BlockedPartitions).Offset);
        }
        finally { await engine.StopAsync(); }
    }

    [Fact]
    public async Task Quarantine_WhenBusinessDeliverySucceeded_ShouldDrainItsOutstandingCommit()
    {
        using var deadline = Deadline();
        var roles = new ChannelRole();
        var scenario = new KafkaScenario { RoleHealth = roles };
        await using var application = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.CommitFailuresRemaining = int.MaxValue;
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 7));
        await scenario.Signal.UntilAsync(() => !consumer.CommitAttempts.IsEmpty, deadline.Token);
        roles.Faulted = true;
        var drain = Task.WhenAll(application.Services.GetServices<IRoleLifecycleParticipant>()
            .Select(participant => participant.OnRoleQuarantinedAsync("connector", deadline.Token)));
        try
        {
            var attempts = consumer.CommitAttempts.Count;
            await scenario.Signal.UntilAsync(() => consumer.CommitAttempts.Count > attempts, deadline.Token);
            Assert.False(drain.IsCompleted);
            Assert.Empty(consumer.Commits);
        }
        finally { Interlocked.Exchange(ref consumer.CommitFailuresRemaining, 0); }
        await drain.WaitAsync(deadline.Token);
        Assert.Equal([8L], Positions(consumer, 0));
        Assert.Single(scenario.Deliveries);
    }

    [Fact]
    public async Task Input_WhenPartitionWorkWaits_ShouldKeepPollingAndCompleteOtherPartitionsWithoutOvertaking()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        var release = Signal();
        scenario.Receive = context => Metadata(context) is { Partition: 0, Offset: 0 }
            ? release.Task.WaitAsync(context.CancellationToken) : Task.CompletedTask;
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0, 1);
        consumer.Enqueue(KafkaScenario.Record(0, 0), KafkaScenario.Record(0, 1),
            KafkaScenario.Record(1, 0), KafkaScenario.Record(1, 1));

        await scenario.Signal.UntilAsync(() => Positions(consumer, 1).LastOrDefault() == 2, deadline.Token);
        var polling = consumer.Polls;
        await scenario.Signal.UntilAsync(() => consumer.Polls >= polling + 3, deadline.Token);
        Assert.Equal(2L, Positions(consumer, 1)[^1]);
        Assert.Empty(Positions(consumer, 0));
        Assert.Single(scenario.Deliveries, context => Metadata(context).Partition == 0);
        Assert.Equal(2, KafkaScenario.Snapshot(channel).BufferedMessages);
        Assert.DoesNotContain(consumer.Calls, call => call.Method is "Pause" or "Resume" or "Seek");
        Assert.InRange(KafkaScenario.Snapshot(channel).ActiveWorkers, 1, scenario.Options.MaxConcurrentPartitions);

        release.TrySetResult();
        await scenario.Signal.UntilAsync(() => Positions(consumer, 0).LastOrDefault() == 2, deadline.Token);
        Assert.Equal(2L, Positions(consumer, 0)[^1]);
        Assert.Equal([0L, 1L], scenario.Deliveries.Where(context => Metadata(context).Partition == 0)
            .Select(context => Metadata(context).Offset).ToArray());
        AssertSingleConsumerOwner(consumer);
    }

    [Fact]
    public async Task Input_WhenOnePartitionFillsItsShare_ShouldKeepServingTheOtherPartition()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.MaxConcurrentPartitions = 2;
        scenario.Options.MaxBufferedMessages = 4;
        var release = Signal();
        scenario.Receive = context => Metadata(context).Partition == 0
            ? release.Task.WaitAsync(context.CancellationToken) : Task.CompletedTask;
        await using var application = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0, 1);
        consumer.Enqueue(Enumerable.Range(0, 8).Select(offset => KafkaScenario.Record(0, offset)).ToArray());
        consumer.Enqueue(KafkaScenario.Record(1, 17));

        await scenario.Signal.UntilAsync(() => Positions(consumer, 1).Length == 1, deadline.Token);
        Assert.Equal([18L], Positions(consumer, 1));
        var channel = Channel(application);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).BackpressurePausedPartitions == 1, deadline.Token);
        var status = (global::Monica.DataChannel.Abstractions.Communication.IDataChannelEndpointStatus)(object)channel.Pipe.OuterEndpoint.GetMetadata();
        Assert.Equal("Kafka", status.Transport!.Name);
        Assert.Equal(KafkaScenario.TOPIC, status.Transport.Topic);
        Assert.True(status.InputStatus!.Progress!.BufferedBytes > 0);
        Assert.Equal(4, status.InputStatus.Limits!.MaxBufferedMessages);
        var binding = Assert.Single(application.Services.GetRequiredService<KafkaRuntimeBindings>().Capture());
        Assert.Equal(channel.Pipe.Id, binding.ChannelId);
        Assert.Equal(status.Transport.ConsumerGroupId, binding.GroupId);
        Assert.True(consumer.IsPaused(0));
        Assert.False(consumer.IsPaused(1));
        var polls = consumer.Polls;
        await scenario.Signal.UntilAsync(() => consumer.Polls >= polls + 3, deadline.Token);
        Assert.Single(consumer.Calls, call => call.Method == "Pause");
        Assert.DoesNotContain(consumer.Calls, call => call.Method is "Seek" or "Resume");

        release.SetResult();
        await scenario.Signal.UntilAsync(() => Positions(consumer, 0).LastOrDefault() == 8, deadline.Token);
        Assert.Equal(Enumerable.Range(0, 8).Select(value => (long)value),
            scenario.Deliveries.Select(Metadata).Where(item => item.Partition == 0).Select(item => item.Offset));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(80)]
    public async Task Input_WhenRecordExceedsRemainingBytes_ShouldRetryItOnceThereIsRoom(int headerLength)
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.MaxBufferedBytes = 32;
        var release = Signal();
        scenario.Receive = context => Metadata(context).Partition == 0
            ? release.Task.WaitAsync(context.CancellationToken) : Task.CompletedTask;
        await using var application = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0, 1);
        var second = KafkaScenario.Record(1, 23);
        second.Message.Headers.Add("header", new byte[headerLength]);
        consumer.Enqueue(KafkaScenario.Record(0, 0), second);

        await scenario.Signal.UntilAsync(() => consumer.IsPaused(1), deadline.Token);
        var polls = consumer.Polls;
        await scenario.Signal.UntilAsync(() => consumer.Polls >= polls + 2, deadline.Token);
        Assert.DoesNotContain(scenario.Deliveries, context => Metadata(context).Partition == 1);
        Assert.Single(consumer.Calls, call => call.Method == "Seek");

        release.SetResult();
        await scenario.Signal.UntilAsync(() => Positions(consumer, 1).Length == 1, deadline.Token);
        Assert.Equal([24L], Positions(consumer, 1));
        Assert.Single(scenario.Deliveries, context => Metadata(context).Partition == 1);
    }

    [Fact]
    public async Task Input_WhenByteDeferredOnABusyPartition_ShouldDrainItsBacklogBeforeResuming()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.MaxBufferedBytes = 32; // Two records of 14 bytes fit, the third does not.
        var first = Signal();
        var second = Signal();
        scenario.Receive = context => Metadata(context).Offset switch
        {
            0 => first.Task.WaitAsync(context.CancellationToken),
            1 => second.Task.WaitAsync(context.CancellationToken),
            _ => Task.CompletedTask
        };
        await using var application = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 0), KafkaScenario.Record(0, 1), KafkaScenario.Record(0, 2));
        await scenario.Signal.UntilAsync(() => consumer.IsPaused(0), deadline.Token);
        first.TrySetResult();
        await scenario.Signal.UntilAsync(() => scenario.Deliveries.Count == 2, deadline.Token);
        var polls = consumer.Polls;
        await scenario.Signal.UntilAsync(() => consumer.Polls >= polls + 2, deadline.Token);
        Assert.True(consumer.IsPaused(0));
        Assert.DoesNotContain(consumer.Calls, call => call.Method == "Resume");
        second.TrySetResult();
        await scenario.Signal.UntilAsync(() => Positions(consumer, 0).LastOrDefault() == 3, deadline.Token);
        Assert.Equal([0L, 1L, 2L], scenario.Deliveries.Select(context => Metadata(context).Offset));
        Assert.Single(consumer.Calls, call => call.Method == "Seek");
    }

    [Fact]
    public async Task Input_WhenOnlyWorkerIsBusy_ShouldServiceKafkaWithoutABlockingPoll()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        var release = Signal();
        scenario.Receive = context => release.Task.WaitAsync(context.CancellationToken);
        await using var application = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 0));
        await scenario.Signal.UntilAsync(() => !scenario.Deliveries.IsEmpty, deadline.Token);
        var before = consumer.Calls.Count;
        await scenario.Signal.UntilAsync(() => consumer.Calls.Skip(before).Count(call => call.Method == "Consume") >= 2,
            deadline.Token);
        Assert.All(consumer.Calls.Skip(before).Where(call => call.Method == "Consume"),
            call => Assert.Equal(TimeSpan.Zero, call.PollTimeout));
        Assert.DoesNotContain(consumer.Calls, call => call.Method is "Pause" or "Seek");
        release.SetResult();
        await scenario.Signal.UntilAsync(() => !consumer.Commits.IsEmpty, deadline.Token);
    }

    [Fact]
    public async Task Input_WhenOnePartitionHasBacklog_ShouldConsumeInOrderWithoutCyclingPrefetch()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.CommitInterval = TimeSpan.FromSeconds(10);
        scenario.Options.MaxConcurrentPartitions = 1;
        scenario.Options.MaxBufferedMessages = 4;
        await using var application = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0);
        consumer.Enqueue(Enumerable.Range(0, 64).Select(offset => KafkaScenario.Record(0, offset)).ToArray());

        await scenario.Signal.UntilAsync(() => Positions(consumer, 0).LastOrDefault() == 64, deadline.Token);
        Assert.Equal([64L], Positions(consumer, 0));
        Assert.Equal(Enumerable.Range(0, 64).Select(value => (long)value), scenario.Deliveries.Select(context => Metadata(context).Offset));
        Assert.DoesNotContain(consumer.Calls, call => call.Method is "Pause" or "Resume" or "Seek");
    }

    [Fact]
    public async Task Input_WhenWorkersReachCapacity_ShouldBoundRetainedRecordsAndResumeAfterCompletion()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.MaxConcurrentPartitions = 2;
        scenario.Options.MaxBufferedMessages = 2;
        var release = Signal();
        scenario.Receive = context => release.Task.WaitAsync(context.CancellationToken);
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0, 1, 2, 3);
        consumer.Enqueue(Enumerable.Range(0, 4).Select(partition => KafkaScenario.Record(partition, 0)).ToArray());

        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel) is
            { BufferedMessages: 2, ActiveWorkers: 2 }, deadline.Token);
        var polling = consumer.Polls;
        await scenario.Signal.UntilAsync(() => consumer.Polls >= polling + 3, deadline.Token);
        Assert.Equal(2, scenario.Deliveries.Count);
        Assert.Equal(2, consumer.PendingRecords);
        Assert.Empty(consumer.Commits);

        release.TrySetResult();
        await scenario.Signal.UntilAsync(() => consumer.Commits.Count == 4, deadline.Token);
        Assert.Equal([0, 1, 2, 3], consumer.Commits.Select(position => position.Partition.Value).Order().ToArray());
        Assert.All(consumer.Commits, position => Assert.Equal(1, position.Offset.Value));
        Assert.DoesNotContain(consumer.Calls, call => call.Method == "Seek");
        AssertSingleConsumerOwner(consumer);
    }

    [Fact]
    public async Task Input_WhenHeadAlwaysFails_ShouldRetryFinitelyBlockItsPartitionAndContinueHealthyWork()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.ProcessingMaxAttempts = 3;
        scenario.Receive = context => Metadata(context).Partition == 0
            ? Task.FromException(new InvalidDataException("Invalid business record.")) : Task.CompletedTask;
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0, 1);
        consumer.Enqueue(KafkaScenario.Record(0, 7), KafkaScenario.Record(0, 8), KafkaScenario.Record(1, 20));

        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).BlockedPartitions.Count == 1
            && consumer.Commits.Count == 1, deadline.Token);
        var polling = consumer.Polls;
        await scenario.Signal.UntilAsync(() => consumer.Polls >= polling + 3, deadline.Token);
        var failedDeliveries = scenario.Deliveries.Where(context => Metadata(context).Partition == 0).ToArray();
        Assert.Equal(3, failedDeliveries.Length);
        Assert.All(failedDeliveries, context => Assert.Equal(7, Metadata(context).Offset));
        Assert.Empty(Positions(consumer, 0));
        Assert.Equal([21L], Positions(consumer, 1));
        Assert.True(consumer.IsPaused(0));
        var blocked = Assert.Single(KafkaScenario.Snapshot(channel).BlockedPartitions);
        Assert.Equal((KafkaScenario.TOPIC, 0, 7L), (blocked.Topic, blocked.Partition, blocked.Offset));
        Assert.Equal(KafkaConsumerState.Blocked, KafkaScenario.Snapshot(channel).State);
        Assert.True(channel.Pipe.IsNotAvailable);
    }

    [Fact]
    public async Task Input_WhenCommitTemporarilyFails_ShouldRetryOnlyAcknowledgmentWithTheSameNextOffset()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.CommitBatchSize = 1;
        await using var application = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        var firstConfirmedBeforeSecond = false;
        scenario.Receive = context =>
        {
            if (Metadata(context).Offset == 43)
                firstConfirmedBeforeSecond = Positions(consumer, 0).Contains(43L);
            return Task.CompletedTask;
        };
        consumer.CommitFailuresRemaining = 2;
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 42), KafkaScenario.Record(0, 43));

        await scenario.Signal.UntilAsync(() => consumer.Commits.Count == 2, deadline.Token);

        Assert.True(firstConfirmedBeforeSecond);
        Assert.Equal(2, scenario.Deliveries.Count);
        Assert.Equal([43L, 43L, 43L, 44L], consumer.CommitAttempts.Select(position => position.Offset.Value).ToArray());
        Assert.Equal([43L, 44L], Positions(consumer, 0));
        AssertSingleConsumerOwner(consumer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Input_AdvisoryTransportErrorsPreserveAssignmentButNeverRestoreLostOwnership(bool consume)
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        await using var app = await StartAsync(scenario, deadline.Token);
        var channel = Channel(app);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        Assert.False(KafkaScenario.Snapshot(channel).IsAvailable);
        Assert.True(channel.Pipe.IsNotAvailable);
        consumer.Assign(0);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).IsAvailable, deadline.Token);
        consumer.ReportError(ErrorCode.Local_Transport, consume, new ConsumeResult<byte[], byte[]>());
        await scenario.Signal.UntilAsync(() => channel.Pipe.HasExceptions, deadline.Token);
        Assert.True(KafkaScenario.Snapshot(channel).IsAvailable);
        Assert.False(channel.Pipe.IsNotAvailable);
        consumer.Lose(0);
        consumer.ReportError(ErrorCode.Local_Transport, consume);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).AssignedPartitions == 0, deadline.Token);
        Assert.False(KafkaScenario.Snapshot(channel).IsAvailable);
        Assert.DoesNotContain(consumer.Calls, call => call.Method == "Committed");
        Assert.Empty(consumer.Commits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Input_IdleAfterBrokerOutage_RequiresACoordinatorResponseWithoutChangingAnyOffsets(bool emptyAssignment)
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        await using var app = await StartAsync(scenario, deadline.Token);
        var channel = Channel(app);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(emptyAssignment ? [] : [0]);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).IsAvailable, deadline.Token);
        var calls = 0;
        consumer.ReadCommitted = (partition, timeout) =>
        {
            Assert.InRange(timeout.TotalMilliseconds, 1, 250);
            if (Interlocked.Increment(ref calls) == 1) throw new KafkaException(new Error(ErrorCode.Local_TimedOut));
            return [new TopicPartitionOffset(partition, Offset.Unset)];
        };
        consumer.ReportError(ErrorCode.Local_Resolve);
        consumer.ReportError(ErrorCode.Local_AllBrokersDown, consume: true, KafkaScenario.Record(0, Offset.Unset.Value));
        consumer.ReportError(ErrorCode.Local_TimedOut);
        await scenario.Signal.UntilAsync(() => Volatile.Read(ref calls) == 1, deadline.Token);
        Assert.Equal(KafkaConsumerState.Recovering, KafkaScenario.Snapshot(channel).State);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).IsAvailable, deadline.Token);
        Assert.Equal(2, calls);
        Assert.DoesNotContain(consumer.Calls, call => call.Method is "Commit" or "Seek");
        Assert.Empty(scenario.Deliveries);
    }

    [Fact]
    public async Task Input_OwnedConsumeFailureFencesTheOffsetWhileAnotherPartitionContinues()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        await using var app = await StartAsync(scenario, deadline.Token);
        var channel = Channel(app);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0, 1);
        consumer.ReportError(ErrorCode.Local_ValueDeserialization, true, KafkaScenario.Record(0, 6));
        consumer.Enqueue(KafkaScenario.Record(0, 7), KafkaScenario.Record(1, 24));
        await scenario.Signal.UntilAsync(() => !consumer.Commits.IsEmpty, deadline.Token);
        Assert.Equal(KafkaConsumerState.Blocked, KafkaScenario.Snapshot(channel).State);
        Assert.Equal(6, Assert.Single(KafkaScenario.Snapshot(channel).BlockedPartitions).Offset);
        Assert.Empty(Positions(consumer, 0));
        Assert.Equal([25L], Positions(consumer, 1));
    }

    [Fact]
    public async Task Input_OwnershipFailureClosesAdmissionBeforeWaitingForAWorkerToDrain()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        var cancelling = Signal();
        var release = Signal();
        scenario.Receive = async context =>
        {
            using var registration = context.CancellationToken.Register(() => cancelling.TrySetResult());
            await release.Task;
        };
        await using var app = await StartAsync(scenario, deadline.Token);
        var channel = Channel(app);
        var member = Assert.Single(scenario.Clients.Consumers);
        member.Assign(0);
        member.Enqueue(KafkaScenario.Record(0, 1));
        try
        {
            await scenario.Signal.UntilAsync(() => !scenario.Deliveries.IsEmpty, deadline.Token);
            member.ReportError(ErrorCode.Local_AssignmentLost, consume: true);
            await cancelling.Task.WaitAsync(deadline.Token);
            Assert.Equal(0, member.DisposeCalls);
            Assert.True(channel.Pipe.IsNotAvailable);
            Assert.Equal(KafkaConsumerState.Recovering, KafkaScenario.Snapshot(channel).State);
            Assert.Empty(member.Commits);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task Input_AStartedRetryRemainsUnavailableUntilTheHeadIsSettled()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        var release = Signal();
        scenario.Receive = _ => scenario.Deliveries.Count == 1 ? throw new IOException("retry") : release.Task;
        await using var app = await StartAsync(scenario, deadline.Token);
        var channel = Channel(app);
        var member = Assert.Single(scenario.Clients.Consumers);
        member.Assign(0);
        member.Enqueue(KafkaScenario.Record(0, 2));
        try
        {
            await scenario.Signal.UntilAsync(() => scenario.Deliveries.Count == 2, deadline.Token);
            var polls = member.Polls;
            await scenario.Signal.UntilAsync(() => member.Polls >= polls + 2, deadline.Token);
            Assert.Equal(KafkaConsumerState.Retrying, KafkaScenario.Snapshot(channel).State);
            Assert.True(channel.Pipe.IsNotAvailable);
        }
        finally { release.TrySetResult(); }
        await scenario.Signal.UntilAsync(() => !member.Commits.IsEmpty && !channel.Pipe.IsNotAvailable, deadline.Token);
    }

    [Fact]
    public async Task ConsumerDisposalFailure_FencesReplacementAndRemainsObservableAtStop()
    {
        using var deadline = Deadline();
        var signal = new KafkaStateSignal();
        ScriptedKafkaConsumer? member = null;
        var factories = 0;
        var terminal = Signal();
        var engine = new KafkaConsumerEngine(new(KafkaScenario.TOPIC, "cleanup"), callbacks =>
        {
            Interlocked.Increment(ref factories);
            member = new(callbacks, signal) { OnDispose = () => throw new IOException("release failed") };
            return member.Client;
        }, null, (records, _) => Task.FromResult(records.Count), () => false, (_, _) => { },
        snapshot => { if (snapshot.State == KafkaConsumerState.Failed) terminal.TrySetResult(); });
        await engine.StartAsync(deadline.Token);
        member!.ReportError(ErrorCode.Local_AssignmentLost);
        await terminal.Task.WaitAsync(deadline.Token);
        var stop = engine.StopAsync();
        await Assert.ThrowsAsync<AggregateException>(() => stop);
        Assert.Same(stop, engine.StopAsync());
        Assert.Equal(1, factories);
        Assert.Equal(KafkaConsumerState.Failed, engine.Snapshot.State);
    }

    [Fact]
    public async Task Input_WhenIdleAfterATransportError_ShouldRecoverOnAssignmentButNotEmptyPolls()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        await using var app = await StartAsync(scenario, deadline.Token);
        var channel = Channel(app);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).AssignedPartitions == 1, deadline.Token);

        consumer.ReportError(ErrorCode.Local_AllBrokersDown);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).State == KafkaConsumerState.Recovering, deadline.Token);
        var before = consumer.Polls;
        await scenario.Signal.UntilAsync(() => consumer.Polls >= before + 3, deadline.Token);
        Assert.Equal(KafkaConsumerState.Recovering, KafkaScenario.Snapshot(channel).State);

        consumer.Revoke(0);
        consumer.Assign(1);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel) is
            { State: KafkaConsumerState.Polling, AssignedPartitions: 1 }, deadline.Token);
        Assert.Empty(consumer.Commits);
        Assert.Empty(scenario.Deliveries);
    }

    [Fact]
    public async Task Input_WhenOwnedRecordArrivesAfterATransportError_ShouldRecoverBeforeCommit()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        var release = Signal();
        scenario.Receive = context => release.Task.WaitAsync(context.CancellationToken);
        await using var app = await StartAsync(scenario, deadline.Token);
        var channel = Channel(app);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).AssignedPartitions == 1, deadline.Token);
        consumer.ReportError(ErrorCode.Local_AllBrokersDown);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).State == KafkaConsumerState.Recovering, deadline.Token);
        try
        {
            consumer.Enqueue(KafkaScenario.Record(0, 4));
            await scenario.Signal.UntilAsync(() => !scenario.Deliveries.IsEmpty &&
                KafkaScenario.Snapshot(channel).State == KafkaConsumerState.Polling, deadline.Token);
            Assert.Empty(consumer.Commits);
        }
        finally { release.TrySetResult(); }
        await scenario.Signal.UntilAsync(() => !consumer.Commits.IsEmpty, deadline.Token);
    }

    [Fact]
    public async Task Batch_WhenOnePartitionFails_ShouldConfirmOnlySuccessfulResultsAndRetryTheOther()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.CommitBatchSize = 2;
        scenario.Options.CommitInterval = TimeSpan.FromMinutes(1);
        await using var app = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        var channel = Channel(app);
        consumer.CommitError = entry => entry.Partition.Value == 1 ? ErrorCode.RequestTimedOut : ErrorCode.NoError;
        consumer.Assign(0, 1);
        consumer.Enqueue(KafkaScenario.Record(0, 4), KafkaScenario.Record(1, 70));

        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel) is
            { CommittedMessages: 1, UncommittedMessages: 1 }, deadline.Token);
        Assert.Equal(2, consumer.CommitBatches.First().Length);
        Assert.Equal([5L], Positions(consumer, 0));
        consumer.Assign(2);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).AssignedPartitions == 3, deadline.Token);
        Assert.Equal(KafkaConsumerState.Recovering, KafkaScenario.Snapshot(channel).State);
        Assert.NotNull(KafkaScenario.Snapshot(channel).LastCommitError);
        consumer.CommitError = null;
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).CommittedMessages == 2, deadline.Token);
        Assert.Equal([71L], Positions(consumer, 1));
        Assert.All(consumer.CommitBatches.Skip(1), batch => Assert.Equal(1, Assert.Single(batch).Partition.Value));
        Assert.Equal(2, scenario.Deliveries.Count);
    }

    [Fact]
    public async Task Batch_WhenCoordinatorIsUnavailable_ShouldBoundWorkAndCommitAcrossOffsetGaps()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.MaxUncommittedMessages = 2;
        scenario.Options.CommitInterval = TimeSpan.FromMinutes(1);
        await using var app = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        var channel = Channel(app);
        consumer.CommitFailuresRemaining = int.MaxValue;
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 4), KafkaScenario.Record(0, 17), KafkaScenario.Record(0, 21));
        await scenario.Signal.UntilAsync(() => consumer.CommitAttempts.Count >= 2, deadline.Token);
        Assert.Equal([4L, 17L], scenario.Deliveries.Select(context => Metadata(context).Offset));
        Assert.All(consumer.CommitAttempts, entry => Assert.Equal(18L, entry.Offset.Value));
        Assert.Equal(2, KafkaScenario.Snapshot(channel).UncommittedMessages);
        Assert.Equal(ErrorCode.Local_TimedOut.ToString(), KafkaScenario.Snapshot(channel).LastCommitError);
        Interlocked.Exchange(ref consumer.CommitFailuresRemaining, 0);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).CommittedMessages == 3, deadline.Token);
        Assert.Equal([18L, 22L], Positions(consumer, 0));
        Assert.Null(KafkaScenario.Snapshot(channel).LastCommitError);
        Assert.Equal(3, scenario.Deliveries.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Batch_WhenPartitionLeaves_ShouldFlushOnlyForNormalRevocation(bool lost)
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.CommitInterval = TimeSpan.FromMinutes(1);
        var release = Signal();
        scenario.Receive = context => Metadata(context).Offset == 7
            ? release.Task.WaitAsync(context.CancellationToken) : Task.CompletedTask;
        await using var app = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        var channel = Channel(app);
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 3), KafkaScenario.Record(0, 7));
        await scenario.Signal.UntilAsync(() => scenario.Deliveries.Count == 2, deadline.Token);
        Assert.Empty(consumer.CommitAttempts);
        if (lost) consumer.Lose(0); else consumer.Revoke(0);
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).AssignedPartitions == 0, deadline.Token);
        if (lost) Assert.Empty(consumer.CommitAttempts); else Assert.Equal([4L], Positions(consumer, 0));
        Assert.Equal(0, KafkaScenario.Snapshot(channel).UncommittedMessages);
    }

    [Fact]
    public async Task Batch_WhenDeliveryBlocks_ShouldCommitOnlyEarlierCompletedOffsets()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.ProcessingMaxAttempts = 1;
        scenario.Receive = context => Metadata(context).Offset == 17
            ? Task.FromException(new InvalidOperationException("Unsettled record.")) : Task.CompletedTask;
        await using var app = await StartAsync(scenario, deadline.Token);
        var channel = Channel(app);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 4), KafkaScenario.Record(0, 17), KafkaScenario.Record(0, 21));
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel) is
            { CommittedMessages: 1, BlockedPartitions.Count: 1 }, deadline.Token);
        Assert.Equal([5L], Positions(consumer, 0));
        Assert.Equal([4L, 17L], scenario.Deliveries.Select(context => Metadata(context).Offset));
    }

    [Fact]
    public async Task Batch_WhenFollowingDeliveryIsBusy_ShouldFlushTheCompletedPrefixOnItsDeadline()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.CommitInterval = TimeSpan.FromMilliseconds(80);
        var release = Signal();
        scenario.Receive = context => Metadata(context).Offset == 7
            ? release.Task.WaitAsync(context.CancellationToken) : Task.CompletedTask;
        await using var app = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 3), KafkaScenario.Record(0, 7));
        await scenario.Signal.UntilAsync(() => Positions(consumer, 0).Length == 1, deadline.Token);
        Assert.Equal([4L], Positions(consumer, 0));
        release.SetResult();
        await scenario.Signal.UntilAsync(() => Positions(consumer, 0).Length == 2, deadline.Token);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Input_WhenOwnershipChanges_ShouldDrainOldWorkAndIgnoreItsLateResult(bool lost, bool failOldHandler)
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.ProcessingFailureAction = KafkaFailureAction.LogAndSkip;
        scenario.Options.ProcessingMaxAttempts = 1;
        var oldRelease = Signal();
        var replacementRelease = Signal();
        var oldEntered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacementEntered = Signal();
        var attempts = 0;
        scenario.Receive = async context =>
        {
            if (Metadata(context).Partition != 0) return;
            if (Interlocked.Increment(ref attempts) == 1)
            {
                oldEntered.TrySetResult(context.CancellationToken);
                // Deliberately emulate an application that ignores cancellation while completing its I/O.
                await oldRelease.Task;
                if (failOldHandler) throw new InvalidOperationException("Late failure from revoked assignment.");
            }
            else
            {
                replacementEntered.TrySetResult();
                await replacementRelease.Task.WaitAsync(context.CancellationToken);
            }
        };
        await using var application = await StartAsync(scenario, deadline.Token);
        try
        {
            var consumer = Assert.Single(scenario.Clients.Consumers);
            consumer.Assign(0, 1);
            consumer.Enqueue(KafkaScenario.Record(0, 0));
            var oldToken = await oldEntered.Task.WaitAsync(deadline.Token);
            if (lost) consumer.Lose(0); else consumer.Revoke(0);
            consumer.Assign(0);
            consumer.Enqueue(KafkaScenario.Record(0, 0), KafkaScenario.Record(1, 0));
            await scenario.Signal.UntilAsync(() => oldToken.IsCancellationRequested && Positions(consumer, 1).Length == 1,
                deadline.Token);
            Assert.Equal(1, Volatile.Read(ref attempts));
            Assert.Empty(Positions(consumer, 0));
            oldRelease.TrySetResult();
            await replacementEntered.Task.WaitAsync(deadline.Token);
            Assert.Empty(Positions(consumer, 0));
            replacementRelease.TrySetResult();
            await scenario.Signal.UntilAsync(() => Positions(consumer, 0).Length == 1, deadline.Token);
            Assert.Equal([1L], Positions(consumer, 0));
            Assert.Equal(2, Volatile.Read(ref attempts));
            Assert.Equal(0, KafkaScenario.Snapshot(Channel(application)).SkippedMessages);
            AssertSingleConsumerOwner(consumer);
        }
        finally
        {
            oldRelease.TrySetResult();
            replacementRelease.TrySetResult();
        }
    }

    [Fact]
    public async Task ReInitialize_WhenWorkIsRetiring_ShouldWaitForCancellationDrainBeforeCreatingReplacement()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        var canceled = Signal();
        var drain = Signal();
        scenario.Receive = async context =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken); }
            catch (OperationCanceledException)
            {
                canceled.TrySetResult();
                await drain.Task;
            }
        };
        await using var application = await StartAsync(scenario, deadline.Token);
        try
        {
            var channel = Channel(application);
            var original = Assert.Single(scenario.Clients.Consumers);
            original.Assign(0);
            original.Enqueue(KafkaScenario.Record(0, 4));
            await scenario.Signal.UntilAsync(() => scenario.Deliveries.Count == 1, deadline.Token);
            var reinitialize = channel.ReInitialize(deadline.Token);
            await canceled.Task.WaitAsync(deadline.Token);
            Assert.False(reinitialize.IsCompleted);
            Assert.Single(scenario.Clients.Consumers);
            Assert.Equal(0, original.DisposeCalls);
            drain.TrySetResult();
            await reinitialize.WaitAsync(deadline.Token);
            Assert.Equal(1, original.DisposeCalls);
            Assert.Empty(original.Commits);
            Assert.Equal(2, scenario.Clients.Consumers.Count);

            scenario.Receive = _ => Task.CompletedTask;
            var replacement = scenario.Clients.Consumers.Last();
            replacement.Assign(0);
            replacement.Enqueue(KafkaScenario.Record(0, 4));
            await scenario.Signal.UntilAsync(() => replacement.Commits.Count == 1, deadline.Token);
            Assert.Equal([5L], Positions(replacement, 0));
        }
        finally { drain.TrySetResult(); }
    }

    [Fact]
    public async Task Shutdown_WhenInputIsRunning_ShouldCancelAndDrainBeforeDisposingItsNativeConsumer()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        var canceled = Signal();
        var drain = Signal();
        scenario.Receive = async context =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken); }
            catch (OperationCanceledException) { canceled.TrySetResult(); await drain.Task; }
        };
        var application = await StartAsync(scenario, deadline.Token);
        try
        {
            var consumer = Assert.Single(scenario.Clients.Consumers);
            consumer.Assign(0);
            consumer.Enqueue(KafkaScenario.Record(0, 0));
            await scenario.Signal.UntilAsync(() => scenario.Deliveries.Count == 1, deadline.Token);
            var stop = application.DisposeAsync().AsTask();
            await canceled.Task.WaitAsync(deadline.Token);
            Assert.False(stop.IsCompleted);
            Assert.Equal(0, consumer.DisposeCalls);
            drain.TrySetResult();
            await stop.WaitAsync(deadline.Token);
            Assert.Equal(1, consumer.DisposeCalls);
            Assert.Empty(consumer.Commits);
            Assert.DoesNotContain(consumer.Calls, call => call.Method == "Close");
            AssertSingleConsumerOwner(consumer);
        }
        finally { drain.TrySetResult(); await application.DisposeAsync(); }
    }

    [Fact]
    public async Task Input_WhenRawBytesAreSelected_ShouldPreserveTombstonesEmptyValuesAndDetachedMetadata()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.InputPayloadFormat = KafkaInputPayloadFormat.RawBytes;
        await using var application = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        var source = KafkaScenario.Record(0, 0);
        source.Message.Value = [0, 255];
        source.Message.Key = [3, 128];
        byte[] headerValue = [4, 129];
        source.Message.Headers = new Headers { { "same", null }, { "same", [] }, { "same", headerValue } };
        consumer.Assign(0);
        consumer.Enqueue(source, KafkaScenario.Record(0, 1, null), KafkaScenario.Record(0, 2, ""));
        await scenario.Signal.UntilAsync(() => Positions(consumer, 0).LastOrDefault() == 3, deadline.Token);
        source.Message.Value[0] = 99;
        source.Message.Key[0] = 99;
        headerValue[0] = 99;

        var deliveries = scenario.Deliveries.ToArray();
        Assert.Equal([0, 255], Assert.IsType<byte[]>(deliveries[0].Data));
        Assert.Null(deliveries[1].Data);
        Assert.Empty(Assert.IsType<byte[]>(deliveries[2].Data));
        var metadata = Metadata(deliveries[0]);
        Assert.Equal((KafkaScenario.TOPIC, 0, 0L), (metadata.Topic, metadata.Partition, metadata.Offset));
        Assert.Equal(new byte[] { 3, 128 }, metadata.Key);
        Assert.Equal(source.Message.Timestamp, metadata.Timestamp);
        Assert.Equal(["same", "same", "same"], metadata.Headers.Select(header => header.Key).ToArray());
        Assert.Null(metadata.Headers[0].Value);
        Assert.Empty(metadata.Headers[1].Value!);
        Assert.Equal(new byte[] { 4, 129 }, metadata.Headers[2].Value);
        Assert.True(deliveries[0].CancellationToken.CanBeCanceled);
        Assert.Equal(3L, Positions(consumer, 0)[^1]);
    }

    [Fact]
    public async Task Input_WhenUtf8ContainsInvalidBytes_ShouldBlockWithoutDispatchingOrAcknowledging()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.ProcessingMaxAttempts = 1;
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        var invalid = KafkaScenario.Record(0, 0);
        invalid.Message.Value = [255];
        consumer.Assign(0, 1);
        consumer.Enqueue(invalid, KafkaScenario.Record(0, 1), KafkaScenario.Record(1, 0, "healthy"));
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).BlockedPartitions.Count == 1
            && consumer.Commits.Count == 1, deadline.Token);

        var delivered = Assert.Single(scenario.Deliveries);
        Assert.Equal("healthy", delivered.Data);
        Assert.Empty(Positions(consumer, 0));
        Assert.Equal("DecoderFallbackException", Assert.Single(KafkaScenario.Snapshot(channel).BlockedPartitions).Reason);
    }

    [Fact]
    public async Task Input_WhenUtf8IsEmptyOrNull_ShouldDeliverBothWithoutFilteringRecords()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        await using var application = await StartAsync(scenario, deadline.Token);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 0, ""), KafkaScenario.Record(0, 1, null));
        await scenario.Signal.UntilAsync(() => Positions(consumer, 0).LastOrDefault() == 2, deadline.Token);
        var deliveries = scenario.Deliveries.ToArray();
        Assert.Equal("", Assert.IsType<string>(deliveries[0].Data));
        Assert.Null(deliveries[1].Data);
        Assert.Equal(2L, Positions(consumer, 0)[^1]);
    }

    [Fact]
    public async Task Input_WhenSkippingFailedHead_ShouldRetryOnlyCommitAndContinueSamePartition()
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.CommitBatchSize = 1;
        scenario.Options.ProcessingMaxAttempts = 3;
        scenario.Options.ProcessingFailureAction = KafkaFailureAction.LogAndSkip;
        scenario.Receive = context => Metadata(context).Offset == 7
            ? Task.FromException(new InvalidDataException("Journal mismatch.")) : Task.CompletedTask;
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        consumer.CommitFailuresRemaining = 1;
        consumer.Assign(0);
        consumer.Enqueue(KafkaScenario.Record(0, 7), KafkaScenario.Record(0, 8));

        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).CommittedMessages == 2, deadline.Token);
        Assert.Equal([7L, 7L, 7L, 8L], scenario.Deliveries.Select(context => Metadata(context).Offset));
        Assert.Equal([8L, 8L, 9L], consumer.CommitAttempts.Select(position => position.Offset.Value));
        var snapshot = KafkaScenario.Snapshot(channel);
        Assert.Equal(1, snapshot.SkippedMessages);
        Assert.Equal(1, snapshot.ProcessedMessages);
        Assert.Equal(0, snapshot.DeadLetteredMessages);
        Assert.Empty(snapshot.BlockedPartitions);
        Assert.Empty(scenario.Clients.Producers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Input_WhenDeadLettering_ShouldPreserveWireRecordAndWaitForDurableHandoff(bool tombstone)
    {
        using var deadline = Deadline();
        var scenario = new KafkaScenario();
        scenario.Options.CommitBatchSize = 1;
        scenario.Options.ProcessingFailureAction = KafkaFailureAction.DeadLetter;
        scenario.Options.DeadLetterTopic = "failed-sync";
        scenario.Options.ProcessingMaxAttempts = 1;
        scenario.Options.InputPayloadFormat = KafkaInputPayloadFormat.RawBytes;
        scenario.Receive = context => Metadata(context).Offset == 7
            ? Task.FromException(new InvalidDataException("Journal mismatch.")) : Task.CompletedTask;
        var confirmed = new TaskCompletionSource<DeliveryResult<byte[], byte[]>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var forwards = 0;
        scenario.Clients.Produce = (_, token) => Interlocked.Increment(ref forwards) == 1
            ? Task.FromResult(new DeliveryResult<byte[], byte[]> { Status = PersistenceStatus.PossiblyPersisted })
            : confirmed.Task.WaitAsync(token);
        await using var application = await StartAsync(scenario, deadline.Token);
        var channel = Channel(application);
        var consumer = Assert.Single(scenario.Clients.Consumers);
        var producer = Assert.Single(scenario.Clients.Producers);
        var bad = KafkaScenario.Record(0, 7);
        bad.Message.Value = tombstone ? null! : [0xff, 0x00];
        bad.Message.Headers.Add("repeat", [0xf1]);
        bad.Message.Headers.Add("repeat", null);
        consumer.CommitFailuresRemaining = 1;
        consumer.Assign(0);
        consumer.Enqueue(bad, KafkaScenario.Record(0, 8));

        await scenario.Signal.UntilAsync(() => producer.Records.Count == 2, deadline.Token);
        Assert.Empty(consumer.CommitAttempts);
        Assert.Single(scenario.Deliveries);
        confirmed.SetResult(new DeliveryResult<byte[], byte[]> { Status = PersistenceStatus.Persisted });
        await scenario.Signal.UntilAsync(() => KafkaScenario.Snapshot(channel).CommittedMessages == 2, deadline.Token);
        Assert.Equal([8L, 8L, 9L], consumer.CommitAttempts.Select(position => position.Offset.Value));
        Assert.Equal([7L, 8L], scenario.Deliveries.Select(context => Metadata(context).Offset));
        Assert.Equal(1, KafkaScenario.Snapshot(channel).DeadLetteredMessages);
        Assert.Equal(1, KafkaScenario.Snapshot(channel).ProcessedMessages);
        Assert.Equal(0, KafkaScenario.Snapshot(channel).SkippedMessages);
        Assert.All(producer.Records, attempt =>
        {
            Assert.Equal("failed-sync", attempt.Topic);
            Assert.Equal(bad.Message.Key, attempt.Message.Key);
            Assert.Equal(bad.Message.Value, attempt.Message.Value);
            var headers = attempt.Message.Headers;
            Assert.Equal(["repeat", "repeat"], headers.Take(2).Select(header => header.Key));
            Assert.Equal(new byte[] { 0xf1 }, headers[0].GetValueBytes());
            Assert.Null(headers[1].GetValueBytes());
            Assert.Equal(KafkaScenario.TOPIC, Header("topic"));
            Assert.Equal("0", Header("partition"));
            Assert.Equal("7", Header("offset"));
            Assert.Equal("scenario-owner", Header("consumer-group"));
            Assert.Equal("Journal mismatch.", Header("error"));
            string Header(string name) => System.Text.Encoding.UTF8.GetString(headers.GetLastBytes("monica-dlq-" + name));
        });
    }

    [Fact]
    public void Describe_WhenIdentityIsOnlyOnLegacyFailure_ShouldRetainIdKeyAndBrokerPosition()
    {
        var record = KafkaScenario.Record(2, 17);
        var failure = new InvalidOperationException();
        var id = Guid.NewGuid();
        failure.Data[KafkaDeliveryFailure.MessageIdHeader] = id;
        var identity = KafkaDeliveryFailure.Describe(record, failure);
        Assert.Contains(id.ToString(), identity);
        Assert.Contains("resource-2", identity);
        Assert.Contains(record.TopicPartitionOffset.ToString(), identity);
        record.Message.Headers.Add(KafkaDeliveryFailure.MessageIdHeader, "wire-id"u8.ToArray());
        Assert.Contains("MessageId=wire-id", KafkaDeliveryFailure.Describe(record, failure));
    }

    private static async Task<MonicaTestApplication> StartAsync(KafkaScenario scenario, CancellationToken cancellationToken)
    {
        var application = await new KafkaTestApplicationFactory(scenario).CreateAsync(cancellationToken: cancellationToken);
        await scenario.Signal.UntilAsync(() => scenario.Clients.Consumers.Count == 1, cancellationToken);
        return application;
    }

    private static global::Monica.DataChannel.DataChannel Channel(MonicaTestApplication application) =>
        application.Services.GetRequiredService<IDataChannelManager>().Fetch(KafkaScenario.CHANNEL_ID)!;
    private static KafkaMessageMetadata Metadata(ChannelDataContext context) =>
        Assert.IsType<KafkaMessageMetadata>(((IDictionary<string, object?>)context.Metadata)[KafkaMessageMetadata.METADATA_KEY]);
    private static long[] Positions(ScriptedKafkaConsumer consumer, int partition) => consumer.Commits
        .Where(position => position.Partition.Value == partition).Select(position => position.Offset.Value).ToArray();
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }
    private static void AssertSingleConsumerOwner(ScriptedKafkaConsumer consumer) =>
        Assert.Single(consumer.Calls.Select(call => call.ThreadId).Distinct());
}
