using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Monica.AI.Chat.Services;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.Services.Support;
using Xunit;

namespace Test.Monica.AI.Chat;

public sealed class ChatApprovalTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Projection_IdentifiesTheActualFunctionAndRedactsScriptMetadata(bool script, bool snakeCase)
    {
        await using var session = new ChatSession(new ChatSessionSettings("provider", "model"), "Approval", AIChatRuntimeContext.Empty);
        var turn = session.BeginTurn(ChatUserInput.FromText("Review"));
        session.RunContext = new ChatRunContext(session, turn, session.Settings, 1)
        {
            RedactDiagnostic = text => text.Replace("private-key", "[REDACTED]", StringComparison.Ordinal)
        };
        var name = script ? AgentSkillsProvider.RunSkillScriptToolName : "create_order";
        var call = new FunctionCallContent("call", name, new Dictionary<string, object?>
        {
            [snakeCase ? "skill_name" : "skillName"] = "orders",
            [snakeCase ? "script_name" : "scriptName"] = "private-key.py",
            ["request"] = new { customer = "Ada", api_key = "secret-value" }
        });
        var request = new ToolApprovalRequestContent("sdk-id", call);
        var update = new AgentResponseUpdate(ChatRole.Assistant, [request]);
        var projector = new ChatTranscriptProjector(session, turn);

        var approval = Assert.IsType<ChatApprovalRequestEvent>(Assert.Single(projector.Apply(update)));
        Assert.Equal(name, approval.ToolName);
        Assert.Equal(call.CallId, approval.CallId);
        Assert.NotEqual(request.RequestId, approval.ApprovalId);
        Assert.Equal(script ? new ChatSkillScriptSource("orders", "[REDACTED].py") : null, approval.SkillScript);
        Assert.DoesNotContain("private-key", approval.Arguments);
        using var arguments = JsonDocument.Parse(approval.Arguments);
        var preview = arguments.RootElement.GetProperty("request");
        Assert.Equal("[REDACTED]", preview.GetProperty("api_key").GetString());
        Assert.Equal("Ada", preview.GetProperty("customer").GetString());
        Assert.Equal(approval.ApprovalId, session.StorePendingApproval(request));
        Assert.Null(approval.Grant);
        Assert.Throws<InvalidOperationException>(() =>
            session.TakeApprovals([new(approval.ApprovalId, ChatApprovalChoice.AllowForSession)]));
        var response = Assert.Single(session.TakeApprovals([new(approval.ApprovalId, ChatApprovalChoice.AllowOnce)]));
        Assert.True(response.Approved);
        Assert.Throws<InvalidOperationException>(() => session.TakeApprovals([new(approval.ApprovalId, ChatApprovalChoice.AllowOnce)]));
    }

    [Fact]
    public async Task ParallelCalls_RequireOneDecisionPerCall_AndCannotBeReplayed()
    {
        await using var session = new ChatSession(new ChatSessionSettings("provider", "model"), "Batch", AIChatRuntimeContext.Empty);
        var first = session.StorePendingApproval(new ToolApprovalRequestContent("first", new FunctionCallContent("1", "create_order")));
        var second = session.StorePendingApproval(new ToolApprovalRequestContent("second", new FunctionCallContent("2", "approve_order")));
        Assert.Throws<InvalidOperationException>(() => session.TakeApprovals([new(first, ChatApprovalChoice.AllowOnce)]));
        Assert.Throws<InvalidOperationException>(() => session.TakeApprovals([new(first, ChatApprovalChoice.AllowOnce), new("unknown", ChatApprovalChoice.AllowOnce)]));

        Assert.Throws<ArgumentException>(() => session.TakeApprovals([new(first, ChatApprovalChoice.AllowOnce), new(first, ChatApprovalChoice.Reject)]));

        ChatApprovalDecision[] decisions = [new(second, ChatApprovalChoice.AllowOnce), new(first, ChatApprovalChoice.Reject)];
        var responses = session.TakeApprovals(decisions);
        Assert.False(responses[0].Approved);
        Assert.True(responses[1].Approved);
        Assert.Throws<InvalidOperationException>(() => session.TakeApprovals(decisions));
    }
}
