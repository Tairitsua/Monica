using Monica.DataChannel;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Facades;
using Monica.DataChannel.Middlewares;
using Test.Monica.DataChannel.Support;
using Xunit;

namespace Test.Monica.DataChannel.Middlewares;

public sealed class MessageCaptureTests
{
    [Fact]
    public void Capture_RetainsDetachedEvidenceAcrossMutationEvictionAndClear()
    {
        var capture = new MessageCapture(1) { IsActive = true };
        var children = new List<string?> { "nested", null };
        capture.Capture(new { Children = children }, ChannelFlow.PeerToLocal);
        var original = Assert.Single(capture.GetDebugMessageSnapshots());
        children.Clear();
        capture.Capture("second", ChannelFlow.LocalToPeer);
        Assert.Equal(2, Assert.Single(capture.GetDebugMessageSnapshots()).Sequence);
        capture.ClearDebugMessages();
        Assert.Empty(capture.GetDebugMessageSnapshots());
        Assert.True(capture.IsActive);
        Assert.Contains("nested", original.Payload.Json);
        Assert.Equal(ChannelFlow.PeerToLocal, original.Direction);
    }

    private sealed class Drop : IChannelFilter<string>
    {
        public ValueTask<FilterResult> EvaluateAsync(string message, ChannelContext context, CancellationToken token) =>
            new(message == "skip" ? FilterResult.Filtered("skip") : FilterResult.Continue);
    }

    [Fact]
    public async Task Capture_OnlyRecordsActiveUnfilteredMessagesEvenWhenTheDestinationFails()
    {
        var scenario = new DataChannelScenario();
        scenario.Primary.ToLocal.AddRange([Middleware.Use<Drop>(), Middleware.Use<MessageDebugger<string>>(new CaptureOptions())]);
        var token = TestContext.Current.CancellationToken;
        await using var app = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var facade = scope.Resolve<DataChannelFacade>();
        var row = Assert.Single(ResultAssertions.Success(await facade.GetChannelsStatusAsync(token)));
        var capture = ResultAssertions.Success(await facade.GetCaptureAsync(row.Id, row.Middlewares[1].ComponentKey))!;
        var peer = Assert.IsType<ScenarioPeerEndpoint>(scope.Resolve<IDataChannelManager>().Fetch(row.Id)!.Pipe.PeerEndpoint);
        await peer.InjectAsync("paused", token);
        capture.IsActive = true;
        await peer.InjectAsync("skip", token);
        scenario.Primary.Inner.FailReceive = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => peer.InjectAsync("rejected", token));
        Assert.Contains("rejected", Assert.Single(capture.GetDebugMessageSnapshots()).FormattedContent);
        Assert.Equal(["paused"], scenario.Primary.Inner.Receipts);
    }
}
