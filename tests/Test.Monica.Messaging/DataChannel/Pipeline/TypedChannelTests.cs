using Monica.Core.ObservableInstance.Models;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using ChannelOptions = Monica.DataChannel.ChannelOptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.Core.Modularity.Extensions;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Middlewares;
using Monica.DataChannel.Providers.UDP;
using Monica.DataChannel.Providers;
using Monica.DataChannel.Providers.TCP;
using Monica.DataChannel.Providers.TCP.Utils;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Facades;
using Test.Monica.DataChannel.Support;
using Monica.Modules;
using Test.Monica.DataChannel.Providers;
using Xunit;

namespace Test.Monica.DataChannel.Pipeline;

public sealed class TypedChannelTests
{
    private sealed record Increment(int Value) : IChannelMiddlewareOptions;
    private sealed class Attempt : List<int>;
    private sealed record Result(IPEndPoint Sender, Attempt Attempt, string? InstanceId);
    private sealed class Stamp(Increment increment, Attempt attempt) : IChannelMiddleware<UdpDatagram, UdpDatagram>, IAsyncDisposable
    {
        public ValueTask<UdpDatagram> InvokeAsync(UdpDatagram message, ChannelContext context, CancellationToken token)
        {
            attempt.Add(increment.Value);
            return ValueTask.FromResult(message);
        }
        public ValueTask DisposeAsync() { attempt.Add(-increment.Value); return default; }
    }
    private sealed class Receiver(Channel<Result> results, Attempt attempt) : IChannelReceiver<UdpDatagram>
    {
        public ValueTask ReceiveAsync(UdpDatagram message, ChannelContext context, CancellationToken token) =>
            results.Writer.WriteAsync(new(message.RemoteEndpoint, attempt, context.InstanceId), token);
    }
    private sealed class EmptyFilter : IChannelFilter<UdpDatagram>
    {
        public ValueTask<FilterResult> EvaluateAsync(UdpDatagram message, ChannelContext context, CancellationToken token) =>
            ValueTask.FromResult(message.Payload.IsEmpty ? FilterResult.Filtered("empty") : FilterResult.Continue);
    }

    [Fact]
    public async Task DuplexUdp_UsesLocalWriterAndIsolatedOrderedDeliveryScopes()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var peerAddress = (IPEndPoint)peer.Client.LocalEndPoint!;
        var options = new ChannelOptions
        {
            Id = "typed-udp", Local = new ApplicationEndpoint<Receiver, ReadOnlyMemory<byte>>(),
            Peer = new UdpOptions { Address = "127.0.0.1", Port = 0, RemoteAddress = "127.0.0.1", RemotePort = peerAddress.Port },
            Flow = ChannelFlow.Duplex,
            ToLocalMiddleware = [Middleware.Use<EmptyFilter>(), Middleware.Use<Stamp>(new Increment(5)), Middleware.Use<Stamp>(new Increment(11))]
        };
        Assert.Empty(DataChannelRegistrationValidator.Validate([options]));
        var results = Channel.CreateUnbounded<Result>();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(results).AddScoped<Attempt>();
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels => channels.Add(options)));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(config => config.ExcludeDefault());
            monica.AddAuthorization(auth => auth.ForGroup(DataChannelPermissions.Group).AllowAnonymous());
            monica.AddDataChannel().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        using var host = builder.Build();
        await host.StartAsync(ct);
        var manager = host.Services.GetRequiredService<IDataChannelManager>();
        var writer = manager.GetWriter<ReadOnlyMemory<byte>>(options.Id);
        Assert.Throws<InvalidOperationException>(() => manager.GetWriter<string>(options.Id));
        var endpoint = Assert.IsType<UdpEndpoint>(manager.Fetch(options.Id)!.Pipe.PeerEndpoint);
        var address = endpoint.LocalEndpoint!;
        byte[] bytes = [0, 128, 255];
        await writer.WriteAsync(bytes, ct);
        Assert.Equal(bytes, (await peer.ReceiveAsync(ct)).Buffer);
        await peer.SendAsync(ReadOnlyMemory<byte>.Empty, address, ct);
        await peer.SendAsync(bytes, address, ct);
        await peer.SendAsync(bytes, address, ct);
        var first = await results.Reader.ReadAsync(ct);
        var second = await results.Reader.ReadAsync(ct);
        await using var facadeScope = host.Services.CreateAsyncScope();
        var facade = facadeScope.ServiceProvider.GetRequiredService<DataChannelFacade>();
        var status = Assert.Single(ResultAssertions.Success(await facade.GetChannelsStatusAsync(ct)));
        Assert.NotNull(status.Generation);
        Assert.Equal(status.RegistrationId, first.InstanceId);
        Assert.Equal(status.RegistrationId, second.InstanceId);
        Assert.Equal(1, status.Inbound.Filtered);
        Assert.Null(status.LocalEndpoint.OutputStatus);
        Assert.Equal(1, status.PeerEndpoint.OutputStatus!.CompletedCount);
        Assert.Equal(ChannelWriteState.Completed, status.PeerEndpoint.OutputStatus.LastState);
        Assert.Equal($"{nameof(TypedChannelTests)}.{nameof(Receiver)}", status.LocalContract?.ReceiverType);
        Assert.True(status.LocalContract?.IsApplication);
        Assert.False(status.PeerContract?.IsApplication);
        Assert.Equal(nameof(UdpDatagram), status.PeerContract?.SourceType);
        Assert.Equal(["to-local#1", "to-local#2", "to-local#3"], status.Middlewares.Select(x => x.SlotKey));
        Assert.Equal(1L, status.Middlewares[0].FilteredMessages);
        Assert.Null(status.Middlewares[1].RegisteredOptions);
        var details = ResultAssertions.Success(await facade.GetChannelDetailsAsync(status.Id, status.RegistrationId, ct));
        Assert.Equal("null", details.Middlewares[1].RegisteredOptions?.Json);
        await host.StopAsync(ct);
        Assert.False(results.Reader.TryRead(out _));
        Assert.Equal(peerAddress, first.Sender);
        Assert.NotSame(first.Attempt, second.Attempt);
        Assert.Equal([5, 11, -11, -5], first.Attempt.ToArray());
        Assert.Equal(first.Attempt.ToArray(), second.Attempt.ToArray());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => writer.WriteAsync(bytes, ct).AsTask());
    }

    [Fact]
    public async Task Reinitialize_WhenTypedReleaseFails_ShouldKeepTheGenerationClosedUntilCleanupSucceeds()
    {
        var token = TestContext.Current.CancellationToken;
        var releases = 0;
        var left = new BridgeOptions { OnDispose = () => releases++ };
        var blocked = true;
        var right = new BridgeOptions
        {
            OnDispose = () =>
            {
                if (blocked) throw new IOException("Right endpoint is still open.");
            }
        };
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels => channels.Add(new ChannelOptions
        {
            Id = "bridge", Local = left, Peer = right, Flow = ChannelFlow.Duplex
        })));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(config => config.ExcludeDefault());
            monica.AddExceptionMonitor();
            monica.AddDataChannel().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        using var host = builder.Build();
        await host.StartAsync(token);
        var channel = host.Services.GetRequiredService<IDataChannelManager>().Fetch("bridge")!;
        var pipe = channel.Pipe;
        var original = pipe.Generation;
        try
        {
            await Assert.ThrowsAsync<AggregateException>(() => channel.ReInitialize(token));
            Assert.Contains("Channel cleanup failed", pipe.CaptureInitializationState().Error);
            Assert.True(pipe.IsIngressClosed);
            Assert.Equal(1, host.Services.GetRequiredService<IExceptionMonitor>().Read(pipe.Id, pipe.InstanceId).Total);
            await Assert.ThrowsAsync<AggregateException>(() => channel.ReInitialize(token));
            Assert.Equal(original, pipe.Generation);
            Assert.False(pipe.IsInitialized);
            blocked = false;
            await channel.ReInitialize(token);
            Assert.NotEqual(original, pipe.Generation);
            Assert.True(pipe.IsInitialized);
            Assert.False(pipe.IsIngressClosed);
            Assert.Equal(1, releases);
        }
        finally
        {
            blocked = false;
            await host.StopAsync(token);
        }
    }

    [Fact]
    public async Task DuplexBridge_StopClosesBothInputsBeforeDisposingEitherTarget()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var left = new BridgeOptions();
        var right = new BridgeOptions { AwaitAcknowledgement = true };
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels => channels.Add(new ChannelOptions
        {
            Id = "bridge", Local = left, Peer = right, Flow = ChannelFlow.Duplex
        })));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(config => config.ExcludeDefault());
            monica.AddDataChannel().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        using var host = builder.Build();
        await host.StartAsync(ct);
        var channel = host.Services.GetRequiredService<IDataChannelManager>().Fetch("bridge")!;
        var send = Assert.IsType<BridgeEndpoint>(channel.Pipe.PeerEndpoint).InjectAsync("payload", ct);
        await left.Sending.Task.WaitAsync(ct);
        var stopping = host.StopAsync(ct);
        try
        {
            await Task.WhenAll(left.InputClosed.Task, right.InputClosed.Task).WaitAsync(ct);
            Assert.False(left.Disposed.Task.IsCompleted);
            Assert.False(right.Disposed.Task.IsCompleted);
        }
        finally { left.Finish.TrySetResult(); }
        try
        {
            await send.WaitAsync(ct);
            Assert.False(left.Disposed.Task.IsCompleted);
            Assert.False(right.Disposed.Task.IsCompleted);
        }
        finally { right.Acknowledged.TrySetResult(); }
        await stopping.WaitAsync(ct);
        Assert.True(left.Disposed.Task.IsCompletedSuccessfully);
        Assert.True(right.Disposed.Task.IsCompletedSuccessfully);
    }

    private sealed class AttemptLog
    {
        internal List<FailingAttempt> Attempts { get; } = [];
    }

    private sealed class FailingAttempt : IAsyncDisposable
    {
        internal List<string> Events { get; } = [];
        public FailingAttempt(AttemptLog log) => log.Attempts.Add(this);
        public ValueTask DisposeAsync() { Events.Add("scope disposed"); return default; }
    }

    private sealed class FirstStep(FailingAttempt attempt) : IChannelMiddleware<string, string>, IAsyncDisposable
    {
        public ValueTask<string> InvokeAsync(string message, ChannelContext context, CancellationToken token)
        {
            attempt.Events.Add("first invoked");
            return ValueTask.FromResult(message);
        }

        public ValueTask DisposeAsync() { attempt.Events.Add("first disposed"); return default; }
    }

    private sealed class BrokenStep : IChannelMiddleware<string, string>
    {
        public BrokenStep(FailingAttempt attempt)
        {
            attempt.Events.Add("activation failed");
            throw new InvalidOperationException("Activation failure");
        }
        public ValueTask<string> InvokeAsync(string message, ChannelContext context, CancellationToken token) =>
            throw new InvalidOperationException("Dispatch after failed activation");
    }

    [Fact]
    public async Task Writer_WhenActivationFails_DisposesEarlierStepsAndUsesFreshScopeOnRetry()
    {
        var token = TestContext.Current.CancellationToken;
        var log = new AttemptLog();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(log).AddScoped<FailingAttempt>();
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels => channels.Add(new ChannelOptions
        {
            Id = "failure", Flow = ChannelFlow.LocalToPeer, Local = new WriterEndpoint<string>(), Peer = new BridgeOptions(),
            ToPeerMiddleware = [Middleware.Use<FirstStep>(), Middleware.Use<BrokenStep>()]
        })));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(discovery => discovery.ExcludeDefault());
            monica.AddDataChannel().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        using var host = builder.Build();
        await host.StartAsync(token);
        var writer = host.Services.GetRequiredService<IDataChannelManager>().GetWriter<string>("failure");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => writer.WriteAsync("value", token).AsTask());
        Assert.Equal("Activation failure", error.Message);
        var outcome = await writer.WriteWithOutcomeAsync("value", token);
        Assert.Equal(ChannelWriteState.NotStarted, outcome.State);
        Assert.Equal(error.Message, Assert.IsType<InvalidOperationException>(outcome.Error).Message);
        Assert.Equal(2, log.Attempts.Count);
        Assert.NotSame(log.Attempts[0], log.Attempts[1]);
        Assert.All(log.Attempts, item =>
            Assert.Equal(["first invoked", "activation failed", "first disposed", "scope disposed"], item.Events));
        await host.StopAsync(token);
    }

    private sealed class RejectAndFailCleanup : IChannelMiddleware<string, string>, IAsyncDisposable
    {
        public ValueTask<string> InvokeAsync(string message, ChannelContext context, CancellationToken token) =>
            throw new InvalidOperationException("Rejected at transform");
        public ValueTask DisposeAsync() => ValueTask.FromException(new IOException("Transform cleanup failed"));
    }

    [Fact]
    public async Task Writer_WhenTransformAndCleanupFail_ShouldRetainOneEventWithBothFailuresAndTheOriginalStage()
    {
        var token = TestContext.Current.CancellationToken;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels => channels.Add(new ChannelOptions
        {
            Id = "cleanup", Flow = ChannelFlow.LocalToPeer, Local = new WriterEndpoint<string>(), Peer = new BridgeOptions(),
            ToPeerMiddleware = [Middleware.Use<RejectAndFailCleanup>()]
        })));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(discovery => discovery.ExcludeDefault());
            monica.AddExceptionMonitor();
            monica.AddDataChannel().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        using var host = builder.Build();
        await host.StartAsync(token);
        var channels = host.Services.GetRequiredService<IDataChannelManager>();
        var writer = channels.GetWriter<string>("cleanup");
        var error = await Assert.ThrowsAsync<AggregateException>(() => writer.WriteAsync("value", token).AsTask());
        Assert.Equal(2, error.InnerExceptions.Count);
        var pipe = channels.Fetch("cleanup")!.Pipe;
        var evidence = host.Services.GetRequiredService<IExceptionMonitor>().Read(pipe.Id, pipe.InstanceId, true);
        Assert.Equal(1, evidence.Total);
        var entry = Assert.Single(evidence.Entries);
        Assert.Equal(0, entry.StageIndex);
        Assert.Equal(nameof(ChannelFlow.LocalToPeer), entry.Direction);
        Assert.Equal(typeof(RejectAndFailCleanup).FullName, entry.ComponentType);
        Assert.Contains("Rejected at transform", entry.Details);
        Assert.Contains("Transform cleanup failed", entry.Details);
        await host.StopAsync(token);
    }

    private sealed class PairFramer(TaskCompletionSource closed) : IChannelFramer<int>, IDisposable
    {
        private byte? _prefix;
        public IReadOnlyList<int> Append(ReadOnlySpan<byte> bytes)
        {
            var frames = new List<int>();
            foreach (var b in bytes)
            {
                if (_prefix is not { } prefix) { _prefix = b; continue; }
                frames.Add((prefix << 8) | b);
                _prefix = null;
            }
            return frames;
        }
        public void Dispose() => closed.TrySetResult();
    }

    private sealed class FrameReceiver(Channel<int> frames) : IChannelReceiver<int>
    {
        public ValueTask ReceiveAsync(int frame, ChannelContext context, CancellationToken token) =>
            frames.Writer.WriteAsync(frame, token);
    }

    [Fact]
    public async Task TcpFraming_WhenPeersShareAnAddress_ShouldKeepIndependentReadersAcrossDisconnects()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = Channel.CreateUnbounded<int>();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(frames);
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels => channels.Add(new ChannelOptions
        {
            Id = "framed", Flow = ChannelFlow.PeerToLocal, Local = new ApplicationEndpoint<FrameReceiver>(),
            Peer = new TcpServerOptions
            {
                IsServer = true, ServerAddress = new("framed", new ConnectedExtend { Address = Tuple.Create("127.0.0.1", 0) }),
                Framing = ChannelFraming.Create<int>(() => new PairFramer(closed))
            }
        })));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(config => config.ExcludeDefault());
            monica.AddAuthorization(auth => auth.ForGroup(DataChannelPermissions.Group).AllowAnonymous());
            monica.AddDataChannel().UseNetworkTransport().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        using var host = builder.Build();
        await host.StartAsync(ct);
        var pipe = host.Services.GetRequiredService<IDataChannelManager>().Fetch("framed")!.Pipe;
        var address = Assert.IsType<TcpServerEndpoint>(pipe.PeerEndpoint).LocalEndpoint!;
        using var other = new TcpClient();
        using (var peer = new TcpClient())
        {
            await peer.ConnectAsync(address, ct);
            await peer.GetStream().WriteAsync(new byte[] { 1 }, ct);
            await peer.GetStream().WriteAsync(new byte[] { 2, 3, 4, 5 }, ct);
            Assert.Equal(0x0102, await frames.Reader.ReadAsync(ct));
            Assert.Equal(0x0304, await frames.Reader.ReadAsync(ct));

            // One socket holds a partial frame while the other delivers a complete frame and a prefix.
            await other.ConnectAsync(address, ct);
            await other.GetStream().WriteAsync(new byte[] { 6, 7, 8 }, ct);
            Assert.Equal(0x0607, await frames.Reader.ReadAsync(ct));
            await peer.GetStream().WriteAsync(new byte[] { 9, 10 }, ct);
            Assert.Equal(0x0509, await frames.Reader.ReadAsync(ct));

            await using var facadeScope = host.Services.CreateAsyncScope();
            var facade = facadeScope.ServiceProvider.GetRequiredService<DataChannelFacade>();
            var status = Assert.Single(ResultAssertions.Success(await facade.GetChannelsStatusAsync(ct)));
            Assert.Equal("Connection", status.PeerContract?.FramingLifetime);
            Assert.Equal(2, status.PeerContract?.ActiveReaders);
            Assert.EndsWith(nameof(PairFramer), status.PeerContract?.FramerType);
        }
        await closed.Task.WaitAsync(ct);
        await other.GetStream().WriteAsync(new byte[] { 11 }, ct);
        Assert.Equal(0x080b, await frames.Reader.ReadAsync(ct));
        using var next = new TcpClient();
        await next.ConnectAsync(address, ct);
        await next.GetStream().WriteAsync(new byte[] { 7, 8 }, ct);
        Assert.Equal(0x0708, await frames.Reader.ReadAsync(ct));
        await host.StopAsync(ct);
    }

    // A decoder may release slowly. Its release starts once the read loop has left, so a replacement
    // arriving meanwhile must already find this connection retired.
    private sealed class SlowlyReleasedFramer(
        TaskCompletionSource releasing, TaskCompletionSource resume, IOException? releaseError)
        : IChannelFramer<int>, IAsyncDisposable
    {
        private byte? _prefix;
        public IReadOnlyList<int> Append(ReadOnlySpan<byte> bytes)
        {
            var frames = new List<int>();
            foreach (var b in bytes)
            {
                if (_prefix is not { } prefix) { _prefix = b; continue; }
                frames.Add((prefix << 8) | b);
                _prefix = null;
            }
            return frames;
        }
        public async ValueTask DisposeAsync()
        {
            releasing.TrySetResult();
            await resume.Task;
            if (releaseError is not null) throw releaseError;
        }
    }

    private sealed class TcpWarningLogger : ILogger<TcpServerEndpoint>
    {
        public TaskCompletionSource<Exception> Warning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning && exception is not null)
                Warning.TrySetResult(exception);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TcpServer_WhenReplacementConnectsWhileThePreviousDecoderReleases_ShouldDeliverItsFirstFrames(bool releaseFails)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var releasing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseError = releaseFails ? new IOException("Decoder release failed.") : null;
        var nextReleaseError = releaseError;
        var logger = new TcpWarningLogger();
        var frames = Channel.CreateUnbounded<int>();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(frames);
        builder.Services.AddSingleton<ILogger<TcpServerEndpoint>>(logger);
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels => channels.Add(new ChannelOptions
        {
            Id = "framed", Flow = ChannelFlow.PeerToLocal, Local = new ApplicationEndpoint<FrameReceiver>(),
            Peer = new TcpServerOptions
            {
                IsServer = true, ServerAddress = new("framed", new ConnectedExtend { Address = Tuple.Create("127.0.0.1", 0) }),
                Framing = ChannelFraming.Create<int>(() =>
                    new SlowlyReleasedFramer(releasing, resume, Interlocked.Exchange(ref nextReleaseError, null)))
            }
        })));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(config => config.ExcludeDefault());
            monica.AddDataChannel().UseNetworkTransport().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        using var host = builder.Build();
        try
        {
            await host.StartAsync(ct);
            var pipe = host.Services.GetRequiredService<IDataChannelManager>().Fetch("framed")!.Pipe;
            var address = Assert.IsType<TcpServerEndpoint>(pipe.PeerEndpoint).LocalEndpoint!;
            using (var peer = new TcpClient())
            {
                await peer.ConnectAsync(address, ct);
                await peer.GetStream().WriteAsync(new byte[] { 1, 2 }, ct);
                Assert.Equal(0x0102, await frames.Reader.ReadAsync(ct));
            }
            await releasing.Task.WaitAsync(ct);
            Assert.Empty(host.Services.GetRequiredService<TcpConnectionRuntime>().GetServerClients("framed"));
            using var replacement = new TcpClient();
            await replacement.ConnectAsync(address, ct);
            await replacement.GetStream().WriteAsync(new byte[] { 3, 4 }, ct);
            Assert.Equal(0x0304, await frames.Reader.ReadAsync(ct));

            resume.TrySetResult();
            if (releaseError is not null)
                Assert.Same(releaseError, await logger.Warning.Task.WaitAsync(ct));
        }
        finally
        {
            resume.TrySetResult();
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    private interface IEnvelope
    {
        int Id { get; }
    }

    private sealed record Envelope(int Id, string Body) : IEnvelope;
    private sealed record DecodedEnvelope(int Id, IEnvelope Envelope, Type PayloadType) : IEnvelope;

    private sealed class EncodeEnvelope : IChannelMiddleware<IEnvelope, string>
    {
        public ValueTask<string> InvokeAsync(IEnvelope message, ChannelContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(message.Id.ToString());
    }

    [Fact]
    public async Task Debugger_OnlyCapturesActiveStageAndKeepsCompleteRuntimeMessages()
    {
        var token = TestContext.Current.CancellationToken;
        var peer = new BridgeOptions();
        peer.Finish.SetResult();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels => channels.Add(new ChannelOptions
        {
            Id = "capture", Local = new WriterEndpoint<IEnvelope>(), Peer = peer, Flow = ChannelFlow.LocalToPeer,
            ToPeerMiddleware =
            [
                Middleware.Use<MessageDebugger<IEnvelope>>(new CaptureOptions(1)),
                Middleware.Use<MessageDebugger<IEnvelope>>(new CaptureOptions(1)),
                Middleware.Use<EncodeEnvelope>()
            ]
        })));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(config => config.ExcludeDefault());
            monica.AddAuthorization(auth => auth.ForGroup(DataChannelPermissions.Group).AllowAnonymous());
            monica.AddDataChannel().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        using var host = builder.Build();
        await host.StartAsync(token);
        await using var facadeScope = host.Services.CreateAsyncScope();
        var facade = facadeScope.ServiceProvider.GetRequiredService<DataChannelFacade>();
        var status = Assert.Single(ResultAssertions.Success(await facade.GetChannelsStatusAsync(token)));
        var first = ResultAssertions.Success(await facade.GetCaptureAsync(
            status.Id, status.Middlewares[0].ComponentKey))!;
        var second = ResultAssertions.Success(await facade.GetCaptureAsync(
            status.Id, status.Middlewares[1].ComponentKey))!;
        var writer = host.Services.GetRequiredService<IDataChannelManager>().GetWriter<IEnvelope>(status.Id);
        second.IsActive = true;
        await writer.WriteAsync(new Envelope(1, "first"), token);
        var latest = new DecodedEnvelope(2, new Envelope(3, new string('界', 4096)), typeof(Envelope));
        await writer.WriteAsync(latest, token);
        second.IsActive = false;
        await writer.WriteAsync(new Envelope(3, "paused"), token);

        Assert.Empty(first.GetDebugMessageSnapshots());
        var message = Assert.Single(second.GetDebugMessageSnapshots());
        Assert.Equal(2, message.Sequence);
        using var json = JsonDocument.Parse(message.FormattedContent);
        Assert.Equal(latest.Id, json.RootElement.GetProperty("Id").GetInt32());
        Assert.EndsWith(nameof(Envelope), json.RootElement.GetProperty("PayloadType").GetString());
        Assert.Equal(latest.Envelope, json.RootElement.GetProperty("Envelope").Deserialize<Envelope>());
        Assert.Equal(message.FormattedContent, message.Payload.Json);
        await host.StopAsync(token);
    }

    private sealed class ReceiptProbe
    {
        public Action<string> Receive { get; set; } = _ => { };
    }

    private sealed class LocalReceiver(ReceiptProbe probe) : IChannelReceiver<string>
    {
        public ValueTask ReceiveAsync(string message, ChannelContext context, CancellationToken token)
        {
            probe.Receive(message);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task LocalReceiver_ConfirmsTheWriteBeforeLateCancellationAndRejectsLateRegistration()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var probe = new ReceiptProbe();
        var declaration = new ChannelOptions
        {
            Id = "local", Flow = ChannelFlow.LocalToPeer,
            Local = new WriterEndpoint<string>(), Peer = new ApplicationEndpoint<LocalReceiver>()
        };
        IDataChannelRegistrar? registrar = null;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(probe);
        builder.Services.AddSingleton(new TransportEndpointTests.ChannelPlan(channels =>
        {
            registrar = channels;
            channels.Add(declaration);
        }));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(config => config.ExcludeDefault());
            monica.AddDataChannel().UseSetup<TransportEndpointTests.ChannelSetup>();
        });
        using var host = builder.Build();
        await host.StartAsync(token);
        Assert.Throws<InvalidOperationException>(() => registrar!.Add(TestChannels.Loopback("late")));
        var manager = host.Services.GetRequiredService<IDataChannelManager>();
        Assert.Null(manager.Fetch("late"));
        var writer = manager.GetWriter<string>(declaration.Id);
        var completed = await writer.WriteWithOutcomeAsync("accepted", token);
        Assert.Equal(ChannelWriteState.Completed, completed.State);
        Assert.Null(completed.Error);
        probe.Receive = _ => throw new IOException("unknown outcome");
        var failed = await writer.WriteWithOutcomeAsync("rejected", token);
        Assert.Equal(ChannelWriteState.Indeterminate, failed.State);
        Assert.IsType<IOException>(failed.Error);
        probe.Receive = _ => cancel.Cancel();
        var cancelled = await writer.WriteWithOutcomeAsync("accepted", cancel.Token);
        Assert.Equal(ChannelWriteState.Completed, cancelled.State);
        Assert.IsAssignableFrom<OperationCanceledException>(cancelled.Error);
        var skipped = await writer.WriteWithOutcomeAsync("never sent", cancel.Token);
        Assert.Equal(ChannelWriteState.NotStarted, skipped.State);
        await host.StopAsync(token);
    }

    private sealed class BridgeOptions : TransportOptions<BridgeEndpoint, string, string>
    {
        internal bool AwaitAcknowledgement { get; init; }
        internal Action? OnDispose { get; init; }
        internal TaskCompletionSource Acknowledged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Sending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource InputClosed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class BridgeEndpoint(BridgeOptions options) : CommunicationEndpointBase<string, string>, IChannelIngress
    {
        public Task InjectAsync(string message, CancellationToken token) => DeliverMessageAsync(message, token);

        protected override async Task WriteAsync(string message, ChannelWriteContext data)
        {
            options.Sending.TrySetResult();
            await options.Finish.Task.WaitAsync(data.CancellationToken);
        }
        public Task DrainIngressAsync(CancellationToken deadline)
        {
            options.InputClosed.TrySetResult();
            return options.AwaitAcknowledgement ? options.Acknowledged.Task.WaitAsync(deadline) : Task.CompletedTask;
        }
        public override Task DisposeAsync(CancellationToken cancellationToken = default)
        {
            options.OnDispose?.Invoke();
            options.Disposed.TrySetResult();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void Validator_ReportsWrongSlotOptionsAndDisabledDirectionsBeforeTransportStartup()
    {
        var invalid = new ChannelOptions
        {
            Id = "invalid", Local = new ApplicationEndpoint<Receiver>(),
            Peer = new UdpOptions { Address = "127.0.0.1", Port = 0 },
            Flow = ChannelFlow.PeerToLocal, ToLocalMiddleware = [Middleware.Use<Stamp>()],
            ToPeerMiddleware = [Middleware.Use<EmptyFilter>()]
        };
        var issues = DataChannelRegistrationValidator.Validate([invalid, invalid]);
        Assert.Contains(issues, i => i.Direction == ChannelFlow.PeerToLocal && i.StageIndex == 0);
        Assert.Contains(issues, i => i.Direction == ChannelFlow.LocalToPeer && i.StageIndex is null);
        Assert.Contains(issues, i => i.Direction is null && i.Reason.Contains("Duplicate"));
    }
}
