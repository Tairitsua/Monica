using Microsoft.Extensions.Logging;
using AwesomeAssertions;
using System.Security.Claims;
using Monica.Core.Identity;
using Monica.DataChannel.Services;
using NSubstitute;
using Monica.Core.Results;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Facades;
using Monica.DataChannel.Middlewares;
using Monica.DataChannel.Models;
using Monica.DataChannel;
using Test.Monica.DataChannel.Support;
using Xunit;

namespace Test.Monica.DataChannel.Facades;

public sealed class DataChannelFacadeTests
{
    [Theory]
    [InlineData("operator-1")]
    [InlineData(null)]
    public async Task Reinitialize_WhenCalledFromCircuit_ShouldOnlyExposeOperatorToBoundedStartup(string? id)
    {
        var scenario = new DataChannelScenario();
        var token = TestContext.Current.CancellationToken;
        var circuit = Substitute.For<ICircuitPrincipalAccessor>();
        circuit.IsInCircuit.Returns(true);
        var signIn = new TaskCompletionSource<ClaimsPrincipal>(TaskCreationOptions.RunContinuationsAsynchronously);
        circuit.GetPrincipalAsync(Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<ClaimsPrincipal>(signIn.Task));
        await using var app = await new DataChannelTestApplicationFactory(scenario, circuit: circuit)
            .CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var context = scope.Resolve<DataChannelInitializationContext>();
        var callers = scope.Resolve<CallerPrincipalScope>();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DataChannelInitiator? captured = null;
        Task? inherited = null;
        async Task CheckAfterReturnAsync()
        {
            await completed.Task;
            Assert.Null(context.Current);
            Assert.Null(callers.Current);
        }
        scenario.Primary.Outer.Initialization = _ =>
        {
            captured = context.Current;
            inherited = CheckAfterReturnAsync();
            return Task.CompletedTask;
        };
        var command = scope.Resolve<DataChannelFacade>().ReInitializeChannelAsync(scenario.Primary.Id, token);
        Assert.False(command.IsCompleted);
        signIn.SetResult(new ClaimsPrincipal(id is null ? new ClaimsIdentity()
            : new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], "circuit")));
        Assert.Equal(ResultStatus.Ok, (await command).Status);
        completed.SetResult();
        await inherited!;
        Assert.NotNull(captured);
        Assert.False(captured.IsAutomatic);
        Assert.Null(context.Current);
        using (captured.UseOperator())
        {
            Assert.NotNull(callers.Current);
            Assert.Equal(id, CallerIdentity.FromPrincipal(callers.Current).Id);
        }
        Assert.Null(callers.Current);
    }

    [Fact]
    public async Task View_WhenGrantedAlone_ShouldProtectLifecycleHistoryAndLiveMiddleware()
    {
        var scenario = new DataChannelScenario();
        var token = TestContext.Current.CancellationToken;
        await using var app = await new DataChannelTestApplicationFactory(scenario, inspectOnly: true)
            .CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var facade = scope.Resolve<DataChannelFacade>();
        var snapshot = ResultAssertions.Success(await facade.GetManagementSnapshotAsync(token));
        var channel = snapshot.Channels.Single();
        Assert.Equal(ResultStatus.Unauthorized, (await facade.StartSetupAsync("missing", token)).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await facade.ClearChannelExceptionsAsync(channel.Id, channel.RegistrationId)).Status);
        var middleware = await facade.GetCaptureAsync(channel.Id, "missing");
        Assert.Equal(ResultStatus.Unauthorized, middleware.Status);
        Assert.Null(middleware.Data);
    }

    [Fact]
    public async Task Capture_WhenOrdinaryRecordsAndBoundedExceptionsExist_ShouldSeparateRetainedLifetimeAndRequestedCounts()
    {
        var scenario = new DataChannelScenario();
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<DataChannelFacade>();
        var channel = scope.Resolve<IDataChannelManager>().Fetch(scenario.Primary.Id)!;
        channel.Pipe.Logger.LogError("No exception for {ChannelId} {ChannelInstanceId}", channel.Id, channel.Pipe.InstanceId);
        scenario.Primary.Outer.FailReceive = true;
        for (var index = 0; index < 4; index++)
        {
            var send = () => scope.Resolve<IDataChannelManager>().GetWriter<string>(channel.Id).WriteAsync($"failure-{index}", scope.CancellationToken).AsTask();
            await send.Should().ThrowAsync<InvalidOperationException>();
        }

        var capture = ResultAssertions.Success(await facade.GetManagementSnapshotAsync(scope.CancellationToken));
        var status = capture.Channels.Single();
        var summary = capture.ExceptionSummary.ChannelSummaries.Single();
        status.Id.Should().Be(scenario.Primary.Id);
        status.GroupId.Should().Be(scenario.Primary.GroupId);
        status.ExceptionCount.Should().Be(3);
        status.TotalExceptionCount.Should().Be(4);
        status.MaxHistorySize.Should().Be(3);
        summary.CapturedAt.Should().Be(status.CapturedAt);
        summary.CurrentExceptionCount.Should().Be(status.ExceptionCount);
        summary.TotalExceptionCount.Should().Be(status.TotalExceptionCount);
        capture.ExceptionSummary.TotalHistoricalExceptions.Should().Be(4);
        capture.ExceptionSummary.TotalCurrentExceptions.Should().Be(3);
        capture.ExceptionSummary.ChannelsWithExceptions.Should().Be(1);
        ResultAssertions.Success(await facade.GetChannelsStatusAsync(scope.CancellationToken)).Single().TotalExceptionCount.Should().Be(4);
        ResultAssertions.Success(await facade.GetExceptionSummaryAsync(scope.CancellationToken)).TotalHistoricalExceptions.Should().Be(4);

        var detail = ResultAssertions.Success(await facade.GetChannelExceptionsAsync(channel.Id, 1, scope.CancellationToken));
        detail.CurrentExceptions.Should().Be(3);
        detail.TotalExceptions.Should().Be(4);
        detail.RequestedCount.Should().Be(1);
        var last = detail.Exceptions.Single();
        last.Sequence.Should().Be(4);
        last.Message.Should().Contain("failure-3");
        last.Details.Should().Contain(nameof(EndpointBehavior.ReceiveAsync));
        last.Direction.Should().Be("LocalToPeer");
        last.ComponentType.Should().Contain(nameof(ScenarioPeerEndpoint));
        status.Exceptions!.Entries.Should().BeEmpty();
        status.Outbound.Failed.Should().Be(4);
        last.CaptureError.Should().BeNull();
        ResultAssertions.Success(await facade.GetChannelExceptionsAsync(channel.Id, 0, scope.CancellationToken)).Exceptions.Should().BeEmpty();

        var stale = Guid.NewGuid().ToString("N");
        Assert.Equal(ResultStatus.BadRequest, (await facade.ClearChannelExceptionsAsync(channel.Id, stale)).Status);
        Assert.Equal(ResultStatus.BadRequest, (await facade.GetChannelDetailsAsync(channel.Id, stale, scope.CancellationToken)).Status);
        var cleared = await facade.ClearChannelExceptionsAsync(channel.Id, channel.Pipe.InstanceId);
        cleared.Status.Should().Be(ResultStatus.Ok);
        cleared.Message.Should().Contain("Retained channel exceptions");
        var after = ResultAssertions.Success(await facade.GetManagementSnapshotAsync(scope.CancellationToken));
        after.Channels.Single().ExceptionCount.Should().Be(0);
        after.Channels.Single().HasExceptions.Should().BeFalse();
        after.Channels.Single().IsInitialized.Should().BeTrue();
        after.Channels.Single().Exceptions!.Cleared.Should().Be(3);
        after.Channels.Single().Exceptions!.Evicted.Should().Be(1);
        after.ExceptionSummary.TotalHistoricalExceptions.Should().Be(4);
        after.ExceptionSummary.ChannelSummaries.Single().LatestException.Should().BeNull();
        after.Channels.Single().Exceptions!.LastAt.Should().Be(last.Timestamp);
        detail.Exceptions.Single().Message.Should().Contain("failure-3", "an earlier capture remains frozen after clear");
    }

    [Fact]
    public async Task Capture_WhenMonitorIsDisabled_ShouldStillReportDeliveryProgress()
    {
        var scenario = new DataChannelScenario();
        var token = TestContext.Current.CancellationToken;
        await using var app = await new DataChannelTestApplicationFactory(scenario, historyCapacity: 0)
            .CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var channel = scope.Resolve<IDataChannelManager>().Fetch(scenario.Primary.Id)!;
        await Assert.IsType<ScenarioPeerEndpoint>(channel.Pipe.PeerEndpoint).InjectAsync("received", token);
        var status = Assert.Single(ResultAssertions.Success(await scope.Resolve<DataChannelFacade>().GetChannelsStatusAsync(token)));
        Assert.Null(status.Exceptions);
        Assert.Equal(1, status.Inbound.Completed);
        Assert.NotNull(status.Inbound.LastCompletedAt);
        Assert.Equal(0, status.Outbound.Completed);
    }

    [Fact]
    public async Task Capture_UsesExactStageKeysAndRejectsRetiredGenerations()
    {
        var scenario = new DataChannelScenario();
        scenario.Primary.ToPeer.AddRange([Middleware.Use<MessageDebugger<string>>(new CaptureOptions(2)),
            Middleware.Use<MessageDebugger<string>>(new CaptureOptions(3))]);
        var token = TestContext.Current.CancellationToken;
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: token);
        await using var scope = application.CreateScope(token);
        var facade = scope.Resolve<DataChannelFacade>();
        var channel = scope.Resolve<IDataChannelManager>().Fetch(scenario.Primary.Id)!;
        var before = Assert.Single(ResultAssertions.Success(await facade.GetChannelsStatusAsync(token)));
        var key = before.Middlewares[0].ComponentKey;
        var first = ResultAssertions.Success(await facade.GetCaptureAsync(channel.Id, key))!;
        var second = ResultAssertions.Success(await facade.GetCaptureAsync(channel.Id, before.Middlewares[1].ComponentKey))!;
        Assert.Equal(2, first.MaxQueueSize);
        Assert.Equal(3, second.MaxQueueSize);
        first.IsActive = true;
        Assert.False(second.IsActive);
        await channel.ReInitialize(token);
        var retired = await facade.GetCaptureAsync(channel.Id, key);
        Assert.Equal(ResultStatus.BadRequest, retired.Status);
        Assert.Null(retired.Data);
        var after = Assert.Single(ResultAssertions.Success(await facade.GetChannelsStatusAsync(token)));
        var current = ResultAssertions.Success(await facade.GetCaptureAsync(channel.Id, after.Middlewares[0].ComponentKey))!;
        Assert.NotSame(first, current);
        Assert.False(current.IsActive);
    }

    [Fact]
    public async Task Capture_WhenTheHostHasNoChannelsOrCallerCancels_ShouldReturnAnEmptyCaptureOrPropagateCancellation()
    {
        var scenario = new DataChannelScenario();
        scenario.Channels.Clear();
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<DataChannelFacade>();
        var empty = ResultAssertions.Success(await facade.GetManagementSnapshotAsync(scope.CancellationToken));
        empty.Channels.Should().BeEmpty();
        empty.ExceptionSummary.TotalChannels.Should().Be(0);
        empty.ExceptionSummary.TotalHistoricalExceptions.Should().Be(0);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(scope.CancellationToken);
        cancellation.Cancel();
        var read = () => facade.GetManagementSnapshotAsync(cancellation.Token);
        await read.Should().ThrowAsync<OperationCanceledException>();
        var missing = await facade.GetChannelExceptionsAsync("missing", cancellationToken: scope.CancellationToken);
        missing.Status.Should().Be(ResultStatus.BadRequest);
        missing.Message.Should().Contain("was not found");
        missing.Data.Should().BeNull();
    }
}
