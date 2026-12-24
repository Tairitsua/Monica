using Monica.Core.ObservableInstance.Models;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Extensions;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using ChannelOptions = Monica.DataChannel.ChannelOptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Middlewares;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Providers.ActiveMQ;
using Monica.DataChannel.Providers.Default;
using Monica.DataChannel.Providers.Serial;
using Monica.DataChannel.Providers.TCP;
using Monica.DataChannel.Providers.TCP.Utils;
using Monica.DataChannel.Providers.UDP;
using Monica.Modules;
using Monica.Testing.Hosting;
using NSubstitute;
using Xunit;

namespace Test.Monica.DataChannel.Providers;

public sealed class TransportEndpointTests
{
    [Theory]
    [InlineData(ChannelFlow.PeerToLocal)]
    [InlineData(ChannelFlow.Duplex)]
    public void Validate_WhenActiveMqTopicReceives_ShouldRequireStableSubscriptionIdentity(ChannelFlow flow)
    {
        var topic = new ActiveMqOptions { BrokerUri = "unused", TopicName = "orders", QueueName = "replies" };
        var channel = new ChannelOptions
        {
            Id = "orders", Flow = flow, Peer = topic,
            Local = new ActiveMqOptions { BrokerUri = "unused", QueueName = "local" }
        };

        var missingClient = Assert.Single(DataChannelRegistrationValidator.Validate([channel]));
        Assert.Contains(nameof(ActiveMqOptions.ClientId), missingClient.Reason);
        topic.ClientId = "orders-worker";
        Assert.Empty(DataChannelRegistrationValidator.Validate([channel]));

        topic.SubscriptionName = " ";
        var missingSubscription = Assert.Single(DataChannelRegistrationValidator.Validate([channel]));
        Assert.Contains(nameof(ActiveMqOptions.SubscriptionName), missingSubscription.Reason);
    }

    [Fact]
    public async Task InitAsync_WhenActiveMqClientIdIsBlank_ShouldRejectBeforeOpeningTheBroker()
    {
        var topic = new ActiveMqOptions { BrokerUri = "unused", TopicName = "orders", ClientId = " " };
        var endpoint = new ActiveMqEndpoint(topic, NullLogger<ActiveMqEndpoint>.Instance);
        await Assert.ThrowsAsync<ArgumentException>(nameof(ActiveMqOptions.ClientId),
            () => endpoint.InitAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InitAsync_WhenActiveMqRollbackFails_ShouldCloseTheOriginalConnectionBeforeReopening()
    {
        var token = TestContext.Current.CancellationToken;
        var failed = Substitute.For<Apache.NMS.IConnection>();
        var replacement = Substitute.For<Apache.NMS.IConnection>();
        var opening = new IOException("OpenWire start failed.");
        var closing = new IOException("OpenWire close failed.");
        failed.StartAsync().Returns(Task.FromException(opening));
        failed.CloseAsync().Returns(Task.FromException(closing), Task.FromException(closing), Task.CompletedTask);
        var connections = 0;
        var endpoint = new ActiveMqEndpoint(new ActiveMqOptions { BrokerUri = "unused" },
            NullLogger<ActiveMqEndpoint>.Instance, () => Task.FromResult(++connections == 1 ? failed : replacement));

        var failure = await Assert.ThrowsAsync<AggregateException>(() => endpoint.InitAsync(token));
        Assert.Contains(opening, failure.InnerExceptions);
        Assert.Contains(closing, failure.InnerExceptions);
        Assert.Same(closing, await Assert.ThrowsAsync<IOException>(() => endpoint.InitAsync(token)));
        Assert.Equal(1, connections);
        await endpoint.InitAsync(token);
        Assert.Equal(2, connections);
        await failed.Received(3).CloseAsync();
        await endpoint.DisposeAsync(token);
        await replacement.Received(1).CloseAsync();
    }

    [Fact]
    public void Validate_WhenActiveMqUsesQueuesOrOutputOnly_ShouldAllowOmittedIdentity()
    {
        var queue = new ActiveMqOptions { BrokerUri = "unused", QueueName = "orders" };
        Assert.Empty(queue.ClientId);
        queue.EnrichOrValidate();
        queue.Direction = ConnectionDirection.Output;
        queue.TopicName = "unused";
        queue.EnrichOrValidate();
    }

    [Fact]
    public async Task Udp_WhenHostedWithoutWeb_ShouldReceiveAndReleaseItsSocket()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var builder = Host.CreateApplicationBuilder();
        var probe = new ReceiveProbe();
        builder.Services.AddSingleton(probe);
        builder.Services.AddSingleton(new ChannelPlan(channels => channels.Add("headless", pipe => pipe
            .SetOuterEndpoint(new UdpOptions { Address = "127.0.0.1", Port = 0 })
            .SetInnerEndpoint<RecordingEndpoint>())));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(options => options.ExcludeDefault());
            monica.AddDataChannel().UseSetup<ChannelSetup>();
        });
        using var host = builder.Build();
        await host.StartAsync(deadline.Token);
        var channel = host.Services.GetRequiredService<IDataChannelManager>().Fetch("headless")!;
        var address = Assert.IsType<UdpEndpoint>(channel.Pipe.OuterEndpoint).LocalEndpoint!;
        using var peer = new UdpClient();
        byte[] payload = [0, 128, 255];
        try
        {
            await peer.SendAsync(payload, address, deadline.Token);
            var received = await probe.Messages.Reader.ReadAsync(deadline.Token);
            Assert.Equal(payload, Assert.IsType<byte[]>(received.Data));
        }
        finally { await host.StopAsync(deadline.Token); }
        using var rebound = new UdpClient(address);
        Assert.Equal(address, rebound.Client.LocalEndPoint);
    }

    [Fact]
    public async Task Udp_WhenDuplex_ShouldPreserveBytesAndReleaseBoundSocket()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var peerAddress = (IPEndPoint)peer.Client.LocalEndPoint!;
        var factory = new ChannelFactory(channels => channels.Add("udp", pipe => pipe
            .SetOuterEndpoint(new UdpOptions(ConnectionDirection.InputAndOutput)
            {
                Address = "127.0.0.1", Port = 0,
                RemoteAddress = "127.0.0.1", RemotePort = peerAddress.Port
            }).SetInnerEndpoint<RecordingEndpoint>()));
        IPEndPoint address;
        await using (var application = await factory.CreateAsync(cancellationToken: deadline.Token))
        {
            var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("udp")!;
            byte[] expected = [0, 1, 3, 127, 128, 255];
            await channel.SendDataFromInnerAsync(expected, deadline.Token);
            var sent = await peer.ReceiveAsync(deadline.Token);
            Assert.Equal(expected, sent.Buffer);
            address = sent.RemoteEndPoint;
            await peer.SendAsync(expected, address, deadline.Token);
            var received = await factory.Probe.Messages.Reader.ReadAsync(deadline.Token);
            Assert.Equal(expected, Assert.IsType<byte[]>(received.Data));
            Assert.True(received.CancellationToken.CanBeCanceled);
        }
        using var rebound = new UdpClient(address);
        Assert.Equal(address.Port, ((IPEndPoint)rebound.Client.LocalEndPoint!).Port);
    }

    [Fact]
    public async Task Udp_WhenBindFailsThenReinitialized_ShouldReportFailureAndRecover()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var occupied = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var address = (IPEndPoint)occupied.Client.LocalEndPoint!;
        var factory = new ChannelFactory(channels => channels.Add("udp", pipe => pipe
            .SetOuterEndpoint(new UdpOptions { Address = "127.0.0.1", Port = address.Port })));
        await using var application = await factory.CreateAsync(cancellationToken: deadline.Token);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("udp")!;
        Assert.True(channel.Pipe.IsNotAvailable);
        Assert.False(channel.Pipe.IsInitialized);
        Assert.Equal(1, application.Services.GetRequiredService<IExceptionMonitor>().Read(channel.Id, channel.Pipe.InstanceId).Total);
        occupied.Dispose();
        await channel.ReInitialize(deadline.Token);
        Assert.False(channel.Pipe.IsNotAvailable);
        Assert.True(channel.Pipe.IsInitialized);
    }

    [Fact]
    public async Task TcpClient_WhenFirstDeliveryFails_ShouldLogOnceAndContinueReceiving()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = (IPEndPoint)listener.LocalEndpoint;
        var factory = new ChannelFactory(channels => channels.Add("tcp", pipe => pipe
            .SetOuterEndpoint(new TcpClientOptions
            {
                IsClient = true,
                ClientAddress = new("tcp", new ConnectedExtend
                {
                    Address = Tuple.Create("127.0.0.1", address.Port), IsMainConnected = true
                })
            }).SetInnerEndpoint<RecordingEndpoint>()));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Probe.OnReceive = _ => entered.TrySetResult()
            ? Task.FromException(new InvalidOperationException("Delivery rejected."))
            : Task.CompletedTask;
        await using var application = await factory.CreateAsync(cancellationToken: deadline.Token);
        using var peer = await listener.AcceptTcpClientAsync(deadline.Token);
        await peer.GetStream().WriteAsync(new byte[] { 1 }, deadline.Token);
        await entered.Task.WaitAsync(deadline.Token);
        await peer.GetStream().WriteAsync(new byte[] { 2 }, deadline.Token);
        var next = await factory.Probe.Messages.Reader.ReadAsync(deadline.Token);
        Assert.Equal(new byte[] { 2 }, Assert.IsType<byte[]>(next.Data));
        var pipe = application.Services.GetRequiredService<IDataChannelManager>().Fetch("tcp")!.Pipe;
        var window = application.Services.GetRequiredService<IExceptionMonitor>().Read(pipe.Id, pipe.InstanceId, true);
        Assert.Equal("Delivery rejected.", Assert.Single(window.Entries).Message);
        Assert.Equal(1, window.Total);
    }

    [Fact]
    public async Task TcpClient_WhenConnected_ShouldPreserveBinaryPayloadAndAwaitInboundPipeline()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = (IPEndPoint)listener.LocalEndpoint;
        var factory = new ChannelFactory(channels => channels.Add("tcp", pipe => pipe
            .SetOuterEndpoint(new TcpClientOptions
            {
                IsClient = true,
                ClientAddress = new("tcp", new ConnectedExtend
                {
                    Address = Tuple.Create("127.0.0.1", address.Port), IsMainConnected = true
                })
            }).SetInnerEndpoint<RecordingEndpoint>()));
        await using var application = await factory.CreateAsync(cancellationToken: deadline.Token);
        using var peer = await listener.AcceptTcpClientAsync(deadline.Token);
        byte[] expected = [1, 0, 128, 255, 3];
        await peer.GetStream().WriteAsync(expected, deadline.Token);
        var input = await factory.Probe.Messages.Reader.ReadAsync(deadline.Token);
        Assert.Equal(expected, Assert.IsType<byte[]>(input.Data));
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("tcp")!;
        await channel.SendDataFromInnerAsync(expected.AsMemory(), deadline.Token);
        var buffer = new byte[expected.Length];
        await peer.GetStream().ReadExactlyAsync(buffer, deadline.Token);
        Assert.Equal(expected, buffer);

        var originalEpoch = Assert.IsType<Guid>(((IDictionary<string, object?>)input.Metadata)["ConnectionEpoch"]);
        await channel.ReInitialize(deadline.Token);
        using var reconnectedPeer = await listener.AcceptTcpClientAsync(deadline.Token);
        await reconnectedPeer.GetStream().WriteAsync(expected, deadline.Token);
        var nextInput = await factory.Probe.Messages.Reader.ReadAsync(deadline.Token);
        Assert.NotEqual(originalEpoch, Assert.IsType<Guid>(((IDictionary<string, object?>)nextInput.Metadata)["ConnectionEpoch"]));
    }

    [Fact]
    public async Task TcpClient_WhenDisconnected_ShouldFailInsteadOfAcknowledgingUnsentBytes()
    {
        var factory = new ChannelFactory(channels => channels.Add("tcp", pipe => pipe
            .SetOuterEndpoint(new TcpClientOptions
            {
                IsClient = false,
                ClientAddress = new("tcp", new ConnectedExtend { Address = Tuple.Create("127.0.0.1", 1) })
            })));
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("tcp")!;
        await Assert.ThrowsAsync<IOException>(() => channel.SendDataFromInnerAsync(new byte[] { 1 }, TestContext.Current.CancellationToken));
        Assert.Equal(1, application.Services.GetRequiredService<IExceptionMonitor>().Read(channel.Id, channel.Pipe.InstanceId).Total);
    }

    [Fact]
    public async Task TcpServer_WhenBindingFails_ShouldReportItBeforeRegisteringTheListener()
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        occupied.Start();
        var options = ListenerOptions((IPEndPoint)occupied.LocalEndpoint);
        var runtime = new TcpConnectionRuntime();
        await using var server = new TcpServerExtends(runtime);

        Assert.Throws<SocketException>(() => server.Init(options, NullLogger.Instance));
        Assert.False(runtime.TryGetServer(options.ServerAddress.Key, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TcpServer_WhenAcceptIsInterrupted_ShouldBackOffAndRetryUnlessStopped(bool stopDuringDelay)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = (IPEndPoint)listener.LocalEndpoint;
        var options = ListenerOptions(address);
        var runtime = new TcpConnectionRuntime();
        var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        ValueTask<TcpClient> Accept(CancellationToken token) => ++attempts == 1
            ? ValueTask.FromException<TcpClient>(new SocketException((int)SocketError.ConnectionAborted))
            : listener.AcceptTcpClientAsync(token);

        await using (var server = new TcpServerExtends(runtime) { Server = listener })
        {
            server.ReceivedMsgEvent = (message, _) =>
            {
                received.TrySetResult(message.Data);
                return Task.CompletedTask;
            };
            server.StartAccepting(options, NullLogger.Instance, Accept);
            Assert.Equal(1, attempts);

            if (!stopDuringDelay)
            {
                using var peer = new TcpClient();
                await peer.ConnectAsync(address, deadline.Token);
                await peer.GetStream().WriteAsync(new byte[] { 42 }, deadline.Token);
                Assert.Equal(new byte[] { 42 }, await received.Task.WaitAsync(deadline.Token));
            }
        }

        if (stopDuringDelay) Assert.Equal(1, attempts);
        Assert.False(runtime.TryGetServer(options.ServerAddress.Key, out _));
    }

    [Fact]
    public async Task TcpServer_WhenAcceptFaults_ShouldDrainAcceptedClientsBeforeReportingTheFailure()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = (IPEndPoint)listener.LocalEndpoint;
        using var peer = new TcpClient();
        await peer.ConnectAsync(address, deadline.Token);
        using var accepted = await listener.AcceptTcpClientAsync(deadline.Token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new TcpConnectionRuntime();
        var server = new TcpServerExtends(runtime) { Server = listener };
        server.ReceivedMsgEvent = (_, _) =>
        {
            entered.TrySetResult();
            return release.Task;
        };
        var failure = new InvalidOperationException("Accept failed.");
        var first = true;
        server.StartAccepting(ListenerOptions(address), NullLogger.Instance, _ =>
        {
            if (!first) return ValueTask.FromException<TcpClient>(failure);
            first = false;
            return ValueTask.FromResult(accepted);
        });

        await peer.GetStream().WriteAsync(new byte[] { 1 }, deadline.Token);
        await entered.Task.WaitAsync(deadline.Token);
        var stop = server.DisposeAsync().AsTask();
        var waiting = !stop.IsCompleted;
        release.SetResult();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => stop.WaitAsync(deadline.Token));
        Assert.Same(failure, error);
        Assert.True(waiting);
        Assert.Empty(runtime.GetServerClients("loopback"));
    }

    private static TcpServerOptions ListenerOptions(IPEndPoint address) => new()
    {
        IsServer = true,
        ServerAddress = new("loopback", new ConnectedExtend { Address = Tuple.Create(address.Address.ToString(), address.Port) })
    };

    [Fact]
    public async Task TcpServer_WhenTwoListenersShareHost_ShouldSendOnlyToOwnConnections()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var factory = new ChannelFactory(channels =>
        {
            foreach (var id in new[] { "first", "second" })
                channels.Add(id, pipe => pipe.SetOuterEndpoint(new TcpServerOptions
                {
                    IsServer = true,
                    ServerAddress = new(id, new ConnectedExtend { Address = Tuple.Create("127.0.0.1", 0) })
                }).SetInnerEndpoint<RecordingEndpoint>());
        });
        await using var application = await factory.CreateAsync(cancellationToken: deadline.Token);
        var manager = application.Services.GetRequiredService<IDataChannelManager>();
        var first = manager.Fetch("first")!;
        var second = manager.Fetch("second")!;
        using var peerA = new TcpClient();
        using var peerB = new TcpClient();
        await peerA.ConnectAsync(Assert.IsType<TcpServerEndpoint>(first.Pipe.OuterEndpoint).LocalEndpoint!, deadline.Token);
        await peerB.ConnectAsync(Assert.IsType<TcpServerEndpoint>(second.Pipe.OuterEndpoint).LocalEndpoint!, deadline.Token);
        await peerA.GetStream().WriteAsync(new byte[] { 10 }, deadline.Token);
        await peerB.GetStream().WriteAsync(new byte[] { 20 }, deadline.Token);
        await factory.Probe.Messages.Reader.ReadAsync(deadline.Token);
        await factory.Probe.Messages.Reader.ReadAsync(deadline.Token);
        await first.SendDataFromInnerAsync(new byte[] { 11 }, deadline.Token);
        await second.SendDataFromInnerAsync(new byte[] { 22 }, deadline.Token);
        var fromA = new byte[1];
        var fromB = new byte[1];
        await peerA.GetStream().ReadExactlyAsync(fromA, deadline.Token);
        await peerB.GetStream().ReadExactlyAsync(fromB, deadline.Token);
        Assert.Equal((byte)11, fromA[0]);
        Assert.Equal((byte)22, fromB[0]);
    }

    [Fact]
    public async Task Pipeline_WhenReceiverFailsAfterAwait_ShouldPropagateAndRecordFailure()
    {
        var factory = new ChannelFactory(channels => channels.Add("test", pipe => pipe
            .SetOuterEndpoint(new DefaultEndpointOptions()).SetInnerEndpoint<RecordingEndpoint>()));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Probe.OnReceive = async _ =>
        {
            entered.SetResult();
            await release.Task;
            throw new InvalidOperationException("delivery failed");
        };
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("test")!;
        var delivery = channel.SendDataFromOuterAsync("input", TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(delivery.IsCompleted);
        release.SetResult();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => delivery);
        Assert.Equal("delivery failed", exception.Message);
        Assert.Equal(1, application.Services.GetRequiredService<IExceptionMonitor>().Read(channel.Id, channel.Pipe.InstanceId).Total);
    }

    [Fact]
    public async Task Pipeline_WhenAlreadyCanceled_ShouldNotDeliverPayload()
    {
        var factory = new ChannelFactory(channels => channels.Add("test", pipe => pipe
            .SetOuterEndpoint(new DefaultEndpointOptions()).SetInnerEndpoint<RecordingEndpoint>()));
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("test")!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => channel.SendDataFromOuterAsync("input", new CancellationToken(true)));
        Assert.False(factory.Probe.Messages.Reader.TryRead(out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pipeline_WhenTransformReplacesContext_ShouldPreserveDeliveryCancellation(bool cancelDuringTransform)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var deliveryCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var transformEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTransform = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var receiverEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var middleware = new ContextReplacementMiddleware(async context =>
        {
            var replacement = new ChannelDataContext(context.Source, context.Data).CopyMetadata(context);
            context.CancellationToken = CancellationToken.None;
            transformEntered.SetResult();
            await releaseTransform.Task.WaitAsync(deadline.Token);
            return replacement;
        });
        var factory = new ChannelFactory(channels => channels.Add("test", pipe => pipe
            .SetOuterEndpoint(new DefaultEndpointOptions())
            .SetInnerEndpoint<RecordingEndpoint>()
            .AddPipeMiddleware(middleware)));
        factory.Probe.OnReceive = async data =>
        {
            Assert.True(data.CancellationToken.CanBeCanceled);
            receiverEntered.SetResult();
            await Task.Delay(Timeout.Infinite, data.CancellationToken);
        };
        await using var application = await factory.CreateAsync(cancellationToken: deadline.Token);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("test")!;

        var delivery = channel.SendDataFromOuterAsync("input", deliveryCancellation.Token);
        await transformEntered.Task.WaitAsync(deadline.Token);
        if (cancelDuringTransform) deliveryCancellation.Cancel();
        releaseTransform.SetResult();
        if (!cancelDuringTransform)
        {
            await receiverEntered.Task.WaitAsync(deadline.Token);
            deliveryCancellation.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delivery.WaitAsync(deadline.Token));
        Assert.Equal(!cancelDuringTransform, receiverEntered.Task.IsCompleted);
        Assert.False(factory.Probe.Messages.Reader.TryRead(out _));
    }

    [Theory]
    [InlineData(0, 8, StopBits.One)]
    [InlineData(9600, 4, StopBits.One)]
    [InlineData(9600, 8, StopBits.None)]
    public void SerialOptions_WhenInvalid_ShouldRejectBeforeOpeningHardware(int baud, int bits, StopBits stopBits)
    {
        var options = new SerialPortOptions { PortName = "COM1", BaudRate = baud, DataBits = bits, StopBits = stopBits };
        Assert.ThrowsAny<ArgumentException>(options.EnrichOrValidate);
    }

    [Fact]
    public async Task TcpClient_WhenAnotherCircuitDisconnects_ShouldKeepReceivingOnIndependentCircuit()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listenerA = new TcpListener(IPAddress.Loopback, 0);
        using var listenerB = new TcpListener(IPAddress.Loopback, 0);
        listenerA.Start();
        listenerB.Start();
        var factory = new ChannelFactory(channels =>
        {
            foreach (var (id, listener) in new[] { ("first", listenerA), ("second", listenerB) })
                channels.Add(id, pipe => pipe.SetOuterEndpoint(new TcpClientOptions
                {
                    IsClient = true,
                    ClientAddress = new(id, new ConnectedExtend
                    {
                        Address = Tuple.Create("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port),
                        IsMainConnected = true
                    })
                }).SetInnerEndpoint<RecordingEndpoint>());
        });
        await using var application = await factory.CreateAsync(cancellationToken: deadline.Token);
        using var peerA = await listenerA.AcceptTcpClientAsync(deadline.Token);
        using var peerB = await listenerB.AcceptTcpClientAsync(deadline.Token);
        await peerA.GetStream().WriteAsync(new byte[] { 1 }, deadline.Token);
        await peerB.GetStream().WriteAsync(new byte[] { 2 }, deadline.Token);
        await factory.Probe.Messages.Reader.ReadAsync(deadline.Token);
        await factory.Probe.Messages.Reader.ReadAsync(deadline.Token);
        peerA.Dispose();
        var endpointA = Assert.IsType<TcpClientEndpoint>(application.Services.GetRequiredService<IDataChannelManager>().Fetch("first")!.Pipe.OuterEndpoint);
        while (endpointA.IsConnected) await Task.Delay(10, deadline.Token);
        await peerB.GetStream().WriteAsync(new byte[] { 3 }, deadline.Token);
        var received = await factory.Probe.Messages.Reader.ReadAsync(deadline.Token);
        Assert.Equal(new byte[] { 3 }, Assert.IsType<byte[]>(received.Data));
    }

    [Fact]
    public async Task Reinitialize_WhenUdpCancellationCallbackThrows_ShouldStillJoinTheDeliveryBeforeReopening()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var factory = new ChannelFactory(channels => channels.Add("udp", pipe => pipe
            .SetOuterEndpoint(new UdpOptions { Address = "127.0.0.1", Port = 0 })
            .SetInnerEndpoint<RecordingEndpoint>()));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackFailure = new IOException("Delivery cancellation failed.");
        factory.Probe.OnReceive = async data =>
        {
            using var registration = data.CancellationToken.Register(() =>
            {
                cancelled.TrySetResult();
                throw callbackFailure;
            });
            entered.TrySetResult();
            await release.Task;
        };
        await using var application = await factory.CreateAsync(cancellationToken: deadline.Token);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("udp")!;
        var endpoint = Assert.IsType<UdpEndpoint>(channel.Pipe.OuterEndpoint);
        using var peer = new UdpClient();
        await peer.SendAsync(new byte[] { 1 }, endpoint.LocalEndpoint!, deadline.Token);
        await entered.Task.WaitAsync(deadline.Token);
        var restart = channel.ReInitialize(deadline.Token);
        try
        {
            await cancelled.Task.WaitAsync(deadline.Token);
            Assert.False(restart.IsCompleted);
        }
        finally { release.TrySetResult(); }
        var failure = await Assert.ThrowsAsync<AggregateException>(() => restart);
        Assert.Contains(callbackFailure, failure.Flatten().InnerExceptions);
        Assert.Null(endpoint.LocalEndpoint);
        await channel.ReInitialize(deadline.Token);
        Assert.NotNull(endpoint.LocalEndpoint);
    }

    [Fact]
    public async Task Shutdown_WhenInnerReceiverIsBlocked_ShouldCancelIngressBeforeDisposingInner()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var factory = new ChannelFactory(channels => channels.Add("udp", pipe => pipe
            .SetOuterEndpoint(new UdpOptions { Address = "127.0.0.1", Port = 0 })
            .SetInnerEndpoint<RecordingEndpoint>()));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Probe.OnReceive = async data =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, data.CancellationToken); }
            finally { finished.SetResult(); }
        };
        factory.Probe.OnDispose = () => finished.Task;
        var application = await factory.CreateAsync(cancellationToken: deadline.Token);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("udp")!;
        var endpoint = Assert.IsType<UdpEndpoint>(channel.Pipe.OuterEndpoint).LocalEndpoint!;
        using var peer = new UdpClient();
        await peer.SendAsync(new byte[] { 1 }, endpoint, deadline.Token);
        await entered.Task.WaitAsync(deadline.Token);
        await application.DisposeAsync().AsTask().WaitAsync(deadline.Token);
        Assert.True(finished.Task.IsCompleted);
    }

    public sealed record ChannelPlan(Action<IDataChannelRegistrar> Configure);

    public sealed class ChannelSetup(ChannelPlan plan) : IDataChannelSetup
    {
        public void Setup(IDataChannelRegistrar channels) => plan.Configure(channels);
    }

    public sealed class ReceiveProbe
    {
        public Channel<ChannelDataContext> Messages { get; } = Channel.CreateUnbounded<ChannelDataContext>();
        public Func<ChannelDataContext, Task>? OnReceive { get; set; }
        public Func<Task>? OnDispose { get; set; }
    }

    public sealed class RecordingEndpoint(ReceiveProbe probe) : DefaultChannelEndpoint
    {
        public override Task DisposeAsync(CancellationToken cancellationToken = default) => probe.OnDispose?.Invoke() ?? Task.CompletedTask;
        public override async Task ReceiveDataAsync(ChannelDataContext data)
        {
            if (probe.OnReceive is { } callback) await callback(data);
            await probe.Messages.Writer.WriteAsync(data, data.CancellationToken);
        }
    }

    private sealed class ContextReplacementMiddleware(Func<ChannelDataContext, Task<ChannelDataContext>> transform)
        : PipelineTransformMiddlewareBase
    {
        public override Task<ChannelDataContext> PassAsync(ChannelDataContext context) => transform(context);
    }

    private sealed class ChannelFactory(Action<IDataChannelRegistrar> configure) : MonicaTestApplicationFactory<RecordingEndpoint>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.DataChannel");

        public ReceiveProbe Probe { get; } = new();
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddExceptionMonitor();
            builder.AddDataChannel().UseNetworkTransport().UseSetup<ChannelSetup>();
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddSingleton(new ChannelPlan(configure));
            services.AddSingleton(Probe);
        }
    }
}
