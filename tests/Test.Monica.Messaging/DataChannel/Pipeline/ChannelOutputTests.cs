using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Facades;
using Monica.DataChannel.Metrics;
using Monica.DataChannel.Models;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Providers.TCP;
using Monica.DataChannel.Providers.TCP.Utils;
using Monica.DataChannel.Providers.UDP;
using Monica.Modules;
using Test.Monica.DataChannel.Providers;
using Test.Monica.DataChannel.Support;
using Xunit;

namespace Test.Monica.DataChannel.Pipeline;

public sealed class ChannelOutputTests
{
    private sealed class SimpleWriter : IChannelWriter<int>
    {
        internal int Calls { get; private set; }
        public ValueTask WriteAsync(int message, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (message < 0) throw new IOException();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task OrdinaryWriter_OptionalEvidenceNeverRetriesOrGuessesAfterFailure()
    {
        var writer = new SimpleWriter();
        var skipped = await writer.WriteWithOutcomeAsync(1, new CancellationToken(true));
        Assert.Equal(ChannelWriteState.NotStarted, skipped.State);
        Assert.IsType<OperationCanceledException>(skipped.Error);
        Assert.Equal(0, writer.Calls);
        var failed = await writer.WriteWithOutcomeAsync(-1, TestContext.Current.CancellationToken);
        Assert.Equal(ChannelWriteState.Indeterminate, failed.State);
        Assert.IsType<IOException>(failed.Error);
        Assert.Equal(ChannelWriteState.Completed, (await writer.WriteWithOutcomeAsync(1, TestContext.Current.CancellationToken)).State);
        Assert.Equal(2, writer.Calls);
    }

    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_ticks);
        public void Advance(int seconds) => _ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }

    private sealed class Target(Func<ChannelDataContext, Task> send)
        : CommunicationEndpointBase<UdpOptions>(new() { Address = "127.0.0.1", Port = 0 }), IChannelOutput
    {
        public bool? IsOutputAvailable => true;
        public override Task ReceiveDataAsync(ChannelDataContext data) => send(data);
        public override ConnectionDirection SupportedConnectionDirection() => ConnectionDirection.Output;
    }

    [Fact]
    public async Task Status_TracksOldestLiveAttemptAcrossOutOfOrderCompletionAndRecovery()
    {
        var clock = new Clock();
        var tracker = new ChannelOutputTracker(null, clock);
        var token = TestContext.Current.CancellationToken;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var target = new Target(data =>
        {
            data.BeginWrite();
            return ((TaskCompletionSource)data.Data!).Task.WaitAsync(token);
        });
        var one = tracker.DispatchAsync(target, new(ChannelSide.Inner, first));
        clock.Advance(6);
        var two = tracker.DispatchAsync(target, new(ChannelSide.Inner, second));
        clock.Advance(5);
        var stuck = tracker.Capture(true);
        Assert.Equal(2, stuck.ActiveWrites);
        Assert.Equal(TimeSpan.FromSeconds(11), stuck.OldestActiveWriteDuration);
        second.SetResult();
        await two;
        Assert.Equal(TimeSpan.FromSeconds(11), tracker.Capture(true).OldestActiveWriteDuration);
        first.SetResult();
        await one;
        Assert.Equal(2, tracker.Capture(true).CompletedCount);
        clock.Advance(600);
        Assert.Equal(2, stuck.ActiveWrites);

        var failure = new Target(data =>
        {
            data.BeginWrite();
            throw new IOException("private text");
        });
        for (var expected = 1; expected <= 2; expected++)
        {
            await Assert.ThrowsAsync<IOException>(() => tracker.DispatchAsync(failure, new(ChannelSide.Inner, null)));
            Assert.Equal(expected, tracker.Capture(true).ConsecutiveFailures);
        }
        await tracker.DispatchAsync(target, new(ChannelSide.Inner, first));
        var recovered = tracker.Capture(true);
        Assert.Equal(0, recovered.ConsecutiveFailures);
        Assert.Equal(2, recovered.FailedCount);
        Assert.Equal(2, recovered.IndeterminateCount);
        Assert.Equal(nameof(IOException), recovered.LastError);
        Assert.Null(recovered.OldestActiveWriteDuration);
    }

    [Fact]
    public async Task Status_WhenWaitingBeforeIo_TracksAgeWithoutCountingCancellationAsTransportFailure()
    {
        var clock = new Clock();
        var tracker = new ChannelOutputTracker(null, clock);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var target = new Target(data => Task.Delay(Timeout.Infinite, data.CancellationToken));
        var attempt = tracker.DispatchAsync(target, new(ChannelSide.Inner, null) { CancellationToken = waiting.Token });
        clock.Advance(10);
        var stalled = tracker.Capture(true);
        Assert.Equal(TimeSpan.FromSeconds(10), stalled.OldestPendingDuration);
        Assert.Null(stalled.OldestActiveWriteDuration);
        waiting.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);
        var idle = tracker.Capture(true);
        Assert.Equal(0, idle.ConsecutiveFailures);
        Assert.Equal(1, idle.FailedCount);
        Assert.Equal(0, idle.IndeterminateCount);
    }

    private sealed record Cleanup(Action Action) : IChannelMiddlewareOptions;
    private sealed class ObserveCleanup(Cleanup options)
        : IChannelMiddleware<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>, IDisposable
    {
        public ValueTask<ReadOnlyMemory<byte>> InvokeAsync(ReadOnlyMemory<byte> message, ChannelContext context, CancellationToken token)
            => ValueTask.FromResult(message);
        public void Dispose() => options.Action();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Writer_AfterUdpSend_PreservesCompletionOnLateCancellationOrCleanupFailure(bool cancel)
    {
        using var deadline = Deadline();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var error = new IOException("cleanup failed");
        using var host = await StartAsync(new ChannelOptions
        {
            Id = "output", Flow = ChannelFlow.LocalToPeer, Local = new WriterEndpoint<ReadOnlyMemory<byte>>(),
            Peer = new UdpOptions
            {
                Address = "127.0.0.1", Port = 0, RemoteAddress = "127.0.0.1", RemotePort = ((IPEndPoint)peer.Client.LocalEndPoint!).Port
            },
            ToPeerMiddleware = [Middleware.Use<ObserveCleanup>(new Cleanup(() =>
            {
                if (cancel) source.Cancel();
                else throw error;
            }))]
        }, deadline.Token);
        var writer = host.Services.GetRequiredService<IDataChannelManager>().GetWriter<ReadOnlyMemory<byte>>("output");
        var outcome = await writer.WriteWithOutcomeAsync("hello"u8.ToArray(), source.Token);
        Assert.Equal(ChannelWriteState.Completed, outcome.State);
        if (cancel) Assert.IsAssignableFrom<OperationCanceledException>(outcome.Error);
        else Assert.Same(error, outcome.Error);
        Assert.Equal("hello"u8.ToArray(), (await peer.ReceiveAsync(deadline.Token)).Buffer);
        source.Cancel();
        var skipped = await writer.WriteWithOutcomeAsync("skipped"u8.ToArray(), source.Token);
        Assert.Equal(ChannelWriteState.NotStarted, skipped.State);
        Assert.IsAssignableFrom<OperationCanceledException>(skipped.Error);
        var snapshot = await CaptureAsync(host, deadline.Token);
        Assert.Equal(1, snapshot.CompletedCount);
        Assert.Equal(0, snapshot.FailedCount);
        Assert.Null(snapshot.LastError);
        var channel = host.Services.GetRequiredService<IDataChannelManager>().Fetch("output")!;
        await channel.ReInitialize(deadline.Token);
        var fresh = await CaptureAsync(host, deadline.Token);
        Assert.Equal(0, fresh.CompletedCount);
        Assert.Equal(1, snapshot.CompletedCount);
        await host.StopAsync(deadline.Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tcp_BackpressureSeparatesQueuedCancellationFromUncertainSendAndReconnectsInOrder(bool timeout)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Server.ReceiveBufferSize = 4096;
        listener.Start();
        using var host = await StartAsync(new ChannelOptions
        {
            Id = "output", Flow = ChannelFlow.LocalToPeer, Local = new WriterEndpoint<TcpWrite>(),
            Peer = new TcpClientOptions
            {
                IsClient = true,
                WriteTimeout = TimeSpan.FromSeconds(timeout ? 2 : 30),
                ClientAddress = new("test", new ConnectedExtend { Address = Tuple.Create("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port) })
            }
        }, token);
        using var peer = await listener.AcceptTcpClientAsync(token);
        var manager = host.Services.GetRequiredService<IDataChannelManager>();
        var writer = manager.GetWriter<TcpWrite>("output");
        var runtime = host.Services.GetRequiredService<TcpConnectionRuntime>();
        var client = await ConnectedAsync();
        client.Client!.SendBufferSize = 4096;
        var epoch = client.ConnectionEpoch;
        using var sending = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Some loopback stacks buffer an entire first write even with a small send buffer.
        // Fill until a send actually remains outstanding, without assuming a buffer capacity.
        var payload = new TcpWrite(new byte[128 * 1024]);
        var buffered = 0;
        Task<ChannelWriteOutcome> first;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            first = writer.WriteWithOutcomeAsync(payload, sending.Token).AsTask();
            if (!first.IsCompleted && await Task.WhenAny(first, Task.Delay(200, token)) != first) break;
            Assert.Equal(ChannelWriteState.Completed, (await first).State);
            buffered++;
        }
        var queued = writer.WriteWithOutcomeAsync(new TcpWrite("never"u8.ToArray()), waiting.Token).AsTask();
        var blocked = await CaptureAsync(host, token);
        Assert.Equal(1, blocked.ActiveWrites);
        Assert.Equal(1, blocked.PendingWrites);
        waiting.Cancel();
        Assert.Equal(ChannelWriteState.NotStarted, (await queued.WaitAsync(token)).State);
        Assert.True(client.Connected);
        Assert.Equal(0, (await CaptureAsync(host, token)).ConsecutiveFailures);
        if (!timeout) sending.Cancel();
        var uncertain = await first.WaitAsync(token);
        Assert.Equal(ChannelWriteState.Indeterminate, uncertain.State);
        if (timeout) Assert.IsType<TimeoutException>(uncertain.Error);
        else Assert.IsAssignableFrom<OperationCanceledException>(uncertain.Error);
        var failed = await CaptureAsync(host, token);
        Assert.Equal(1, failed.IndeterminateCount);
        Assert.Equal(0, failed.ActiveWrites);
        Assert.Equal(0, failed.PendingWrites);
        using var replacement = await listener.AcceptTcpClientAsync(token);
        var current = await ConnectedAsync();
        Assert.NotEqual(epoch, current.ConnectionEpoch);
        Assert.Equal(current.ConnectionEpoch, new PipelineComponentInfo(manager.Fetch("output")!.Pipe.OuterEndpoint).ConnectionEpoch);
        await current.SendMsg("hb"u8.ToArray(), NullLogger.Instance, token);
        Assert.Equal(buffered, (await CaptureAsync(host, token)).CompletedCount);
        foreach (var frame in new[] { "one", "two" })
            Assert.Equal(ChannelWriteState.Completed,
                (await writer.WriteWithOutcomeAsync(new TcpWrite(System.Text.Encoding.ASCII.GetBytes(frame)), token)).State);
        var received = new byte[8];
        await replacement.GetStream().ReadExactlyAsync(received, token);
        Assert.Equal("hbonetwo"u8.ToArray(), received);
        var healthy = await CaptureAsync(host, token);
        Assert.Equal(buffered + 2, healthy.CompletedCount);
        await host.StopAsync(token);

        async Task<TcpClientExtends> ConnectedAsync()
        {
            while (true)
            {
                if (runtime.TryGetClient("test", out var connection) && connection is { Connected: true }) return connection;
                await Task.Delay(10, token);
            }
        }
    }

    [Fact]
    public async Task Broadcast_WhenOneTargetWasWritten_DoesNotMisreportTheWholeBatchAsUnsent()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var peer = new TcpClient();
        await peer.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
        var runtime = new TcpConnectionRuntime();
        await using var left = new TcpClientExtends(runtime) { ConnectionName = "fan|a", Connected = true };
        await using var right = new TcpClientExtends(runtime) { ConnectionName = "fan|b", Connected = true };
        runtime.RegisterServerClient("fan:g", "fan|a", left);
        runtime.RegisterServerClient("fan:g", "fan|b", right);
        var connections = runtime.GetServerClients("fan");
        // The second target loses its socket after selection. Only the first can write.
        connections[0].Client = await listener.AcceptTcpClientAsync(token);
        var server = new TcpServerEndpoint(new TcpServerOptions
        {
            IsServer = true, ServerAddress = new("fan", new ConnectedExtend { Address = Tuple.Create("127.0.0.1", 0) })
        }, NullLogger<TcpServerEndpoint>.Instance, runtime);
        var tracker = new ChannelOutputTracker(null, TimeProvider.System);
        var data = new ChannelDataContext(ChannelSide.Inner, new TcpWrite("x"u8.ToArray())) { CancellationToken = token };
        await Assert.ThrowsAsync<IOException>(() => tracker.DispatchAsync(server, data));
        Assert.Equal(ChannelWriteState.Indeterminate, data.WriteState);
        var evidence = Assert.IsType<TcpBroadcastFailure>(server.LastBroadcastFailure);
        Assert.Equal(connections[0].ConnectionEpoch, Assert.Single(evidence.Completed));
        Assert.Equal(connections[1].ConnectionEpoch, evidence.Failed);
        Assert.Equal(0, evidence.Remaining);
        var read = new byte[1];
        await peer.GetStream().ReadExactlyAsync(read, token);
        Assert.Equal("x"u8.ToArray(), read);

        var missing = new ChannelDataContext(ChannelSide.Inner, new TcpWrite("y"u8.ToArray(), "missing")) { CancellationToken = token };
        await Assert.ThrowsAsync<IOException>(() => tracker.DispatchAsync(server, missing));
        Assert.Equal(ChannelWriteState.NotStarted, missing.WriteState);
        Assert.Equal(1, tracker.Capture(true).IndeterminateCount);
    }

    [Fact]
    public async Task Disconnect_WhenPreviousReceiveLoopFinishesLate_PreservesReplacementConnection()
    {
        var runtime = new TcpConnectionRuntime();
        const string name = "fan|same";
        await using var old = new TcpClientExtends(runtime) { ConnectionName = name };
        await using var replacement = new TcpClientExtends(runtime) { ConnectionName = name, Connected = true };
        runtime.RegisterServerClient("fan:g", name, old);
        runtime.HandleServerDisconnect(old);
        runtime.RegisterServerClient("fan:g", name, replacement);
        runtime.HandleServerDisconnect(old);
        Assert.Same(replacement, Assert.Single(runtime.GetServerClients("fan")));
        Assert.True(replacement.IsMainThread);
    }

    [Fact]
    public async Task Metrics_EmitOneSettlementAndDurationWithBoundedTagsPerEndpointAttempt()
    {
        await using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var factory = services.GetRequiredService<IMeterFactory>();
        var meter = factory.Create(DataChannelMetricNames.MeterName);
        var metrics = new MessageMetrics(factory);
        using var listener = new MeterListener();
        var states = new List<string>();
        var durations = new List<double>();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Meter == meter) owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, count, tags, _) =>
        {
            Assert.Equal(DataChannelMetricNames.Writes, instrument.Name);
            Assert.Equal(1, count);
            Assert.Equal(2, tags.Length);
            Assert.Equal("out", tags[0].Value);
            states.Add(Assert.IsType<string>(tags[1].Value));
        });
        listener.SetMeasurementEventCallback<double>((instrument, duration, _, _) =>
        {
            Assert.Equal(DataChannelMetricNames.WriteDuration, instrument.Name);
            durations.Add(duration);
        });
        listener.Start();
        var tracker = new ChannelOutputTracker(metrics, TimeProvider.System);
        var target = new Target(data =>
        {
            if (data.Data is null) throw new IOException("missing");
            data.BeginWrite();
            if (data.Data is false) throw new IOException("interrupted");
            return Task.CompletedTask;
        });
        await tracker.DispatchAsync(target, new(ChannelSide.Inner, true));
        await Assert.ThrowsAsync<IOException>(() => tracker.DispatchAsync(target, new(ChannelSide.Inner, false)));
        await Assert.ThrowsAsync<IOException>(() => tracker.DispatchAsync(target, new(ChannelSide.Inner, null)));
        Assert.Equal(["completed", "indeterminate", "not_started"], states);
        Assert.Equal(3, durations.Count);
        Assert.All(durations, duration => Assert.True(duration >= 0));
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        return deadline;
    }

    private static async Task<ChannelOutputStatus> CaptureAsync(IHost host, CancellationToken token)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var facade = scope.ServiceProvider.GetRequiredService<DataChannelFacade>();
        return Assert.Single(ResultAssertions.Success(await facade.GetChannelsStatusAsync(token))).OuterEndpoint.OutputStatus!;
    }

    private static async Task<IHost> StartAsync(ChannelOptions options, CancellationToken token)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels => channels.Add(options)));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(discovery => discovery.ExcludeDefault());
            monica.AddAuthorization(auth => auth.ForGroup(DataChannelPermissions.Group).AllowAnonymous());
            monica.AddDataChannel().UseNetworkTransport().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        var host = builder.Build();
        await host.StartAsync(token);
        return host;
    }
}
