using Microsoft.Extensions.AI;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.Services.Support;
using Xunit;

namespace Test.Monica.AI.Chat;

public sealed class ChatApprovalTests
{
    [Fact]
    public async Task ParallelCalls_RequireOneDecisionPerCall_AndCannotBeReplayed()
    {
        await using var session = new ChatSession(new ChatSessionSettings("provider", "model"), "Batch", AIChatRuntimeContext.Empty);
        var first = session.StorePendingApproval(new ToolApprovalRequestContent("first", new FunctionCallContent("1", "create_order")));
        var second = session.StorePendingApproval(new ToolApprovalRequestContent("second", new FunctionCallContent("2", "approve_order")));
        Assert.Throws<InvalidOperationException>(() => session.TakeApprovals([new(first, true)]));
        Assert.Throws<InvalidOperationException>(() => session.TakeApprovals([new(first, true), new("unknown", true)]));

        ChatApprovalDecision[] decisions = [new(second, true), new(first, false)];
        var responses = session.TakeApprovals(decisions);
        Assert.False(responses[0].Approved);
        Assert.True(responses[1].Approved);
        Assert.Throws<InvalidOperationException>(() => session.TakeApprovals(decisions));
    }
}
