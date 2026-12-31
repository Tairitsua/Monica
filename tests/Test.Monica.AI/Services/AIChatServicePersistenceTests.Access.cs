using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.AI.Services;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.Core.Authorization;
using NSubstitute;
using Monica.AI.Abstractions;
using Monica.AI.Services.Support;
using Monica.AI.Chat.Models;
using Monica.AI.Chat.Services;
using Monica.AI.Models;
using Monica.AI.Skills;
using Monica.AI.Skills.Services;
using Monica.Core.Authorization.Models;
using Monica.Core.Execution;
using Monica.Modules;

namespace Test.Monica.AI.Services;

public sealed partial class AIChatServicePersistenceTests
{
    [Fact]
    public async Task Grant_FollowsTheLoadedSessionAndOnlyAppliesAfterTheReviewedTurn()
    {
        var executions = 0;
        using var fixture = new RuntimeFixture(native: [Native("post", () => executions++)]);
        var ct = TestContext.Current.CancellationToken;
        fixture.Client.Stream = (i, _, _) => i % 2 == 0 ? [Call("post", i)] : [new TextContent("done")];
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(ct);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), []);
        var requests = new List<ChatApprovalRequestEvent>();
        runner.Changed += () =>
        {
            if (runner.PendingApproval is not { } request || requests.Contains(request)) return;
            requests.Add(request);
            runner.Decide(request, requests.Count == 1 ? ChatApprovalChoice.AllowForSession : ChatApprovalChoice.AllowOnce);
        };

        await runner.SendAsync("initial", new());
        var session = workspace.CurrentSession!;
        var grant = Assert.Single(session.ToolGrants);
        Assert.Equal(grant, Assert.Single(requests).Grant);
        Assert.Equal(ChatAccessMode.Default, session.AccessMode);
        await runner.SendAsync("again", new());
        Assert.Single(requests);
        Assert.Equal([ChatApprovalSource.Granted, ChatApprovalSource.Session],
            session.ExecutionSteps.Where(s => s.Tool is not null).Select(s => s.Tool!.Approval!.Value));
        session.SetAccessMode(ChatAccessMode.FullAccess);
        await runner.SendAsync("delegate", new());
        Assert.Equal(ChatApprovalSource.FullAccess, session.ExecutionSteps.Last(s => s.Tool is not null).Tool!.Approval);
        var snapshot = await fixture.Service.CreateSnapshotAsync(session, ct);
        await using var restored = fixture.Service.RestoreSession(snapshot);
        Assert.Equal(ChatAccessMode.Default, restored.AccessMode);
        Assert.Empty(restored.ToolGrants);
        Assert.Equal(ChatApprovalSource.FullAccess, restored.ExecutionSteps.Last(s => s.Tool is not null).Tool!.Approval);

        await runner.CreateSessionAsync(new(), ct);
        Assert.Empty(workspace.CurrentSession!.ToolGrants);
        Assert.Equal(ChatAccessMode.Default, workspace.CurrentSession.AccessMode);
        await runner.SendAsync("another", new());
        Assert.Equal(2, requests.Count);
        await workspace.SelectSessionAsync(session.SessionId, ct);
        Assert.Same(session, workspace.CurrentSession);
        session.SetAccessMode(ChatAccessMode.Default);
        session.RevokeToolGrant(grant);
        await runner.SendAsync("revoked", new());
        Assert.Equal(3, requests.Count);
        Assert.Equal(5, executions);
    }

    [Fact]
    public async Task FullAccess_StillHonorsDenyAndMandatoryApprovalEvenWithAnotherAutoApprovalRule()
    {
        var executed = new List<string>();
        var policy = new ModuleSkillSystemOption
        {
            ChatToolPolicy = t => t.Name == "hidden" ? ChatToolDecision.Deny : ChatToolDecision.Confirm
        };
        using var fixture = new RuntimeFixture(native:
            [Native("review", () => executed.Add("review")), Native("hidden", () => executed.Add("hidden"))],
            policy: policy, extra: new AdditionalTools([]));
        fixture.Client.Stream = (i, _, _) => i == 0 ? [Call("review", i)] : [new TextContent("done")];
        var ct = TestContext.Current.CancellationToken;
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(ct);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), []);
        var approval = new TaskCompletionSource<ChatApprovalRequestEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Changed += () => { if (runner.PendingApproval is { } pending) approval.TrySetResult(pending); };
        var sending = runner.SendAsync("review", new() { AccessMode = ChatAccessMode.FullAccess });
        var request = await approval.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Null(request.Grant);
        Assert.DoesNotContain(fixture.Client.Requests.Single().Options!.Tools!, t => t.Name == "hidden");
        Assert.Throws<InvalidOperationException>(() => workspace.CurrentSession!.SetAccessMode(ChatAccessMode.Default));
        Assert.Throws<InvalidOperationException>(() => workspace.CurrentSession!.RevokeToolGrant());
        runner.Decide(request, ChatApprovalChoice.AllowForSession);
        Assert.Same(request, runner.PendingApproval);
        runner.Decide(request, ChatApprovalChoice.Reject);
        await sending.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Empty(executed);
        Assert.Empty(workspace.CurrentSession!.ToolGrants);
    }

    [Fact]
    public async Task ReadOnly_RemovesWritesFromDynamicDiscoveryAndTheInvocationPipeline()
    {
        var writes = 0;
        var reads = 0;
        var tools = Enumerable.Range(0, 38).Select(i => Native("lookup_" + i, () => reads++, true))
            .Append(Native("post", () => writes++))
            .Append(Native("unclassified", () => writes++, null)).ToArray();
        using var fixture = new RuntimeFixture(native: tools,
            policy: new ModuleSkillSystemOption { ChatToolPolicy = _ => ChatToolDecision.Allow },
            tools: [AIFunctionFactory.Create(() => writes++, "other")],
            extra: new AdditionalTools([AIFunctionFactory.Create(() => writes++, "late")]));
        fixture.Client.Stream = (i, _, _) => i switch
        {
            0 => [new FunctionCallContent("discover", "search_tools", new Dictionary<string, object?> { ["keyword"] = "lookup" })],
            1 => [Call("lookup_1", i), Call("post", i), Call("unclassified", i), Call("other", i), Call("late", i)],
            _ => [new TextContent("done")]
        };
        var ct = TestContext.Current.CancellationToken;
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(ct);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), []);
        await runner.SendAsync("read", new() { AccessMode = ChatAccessMode.ReadOnly }).WaitAsync(TimeSpan.FromSeconds(6), ct);
        Assert.Null(runner.Error);
        Assert.Equal(ChatAccessMode.ReadOnly, workspace.CurrentSession!.AccessMode);
        Assert.Equal(0, writes);
        Assert.Equal(1, reads);
        Assert.Contains(fixture.Client.Requests[1].Options!.Tools!, t => t.Name == "lookup_1");
        Assert.All(fixture.Client.Requests.SelectMany(r => r.Options!.Tools!), t =>
            Assert.True(t.Name == "search_tools" || t.Name.StartsWith("lookup_", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task CancellingQueuedApprovals_DoesNotInstallAProvisionalGrant()
    {
        var writes = 0;
        using var fixture = new RuntimeFixture(native: [Native("post", () => writes++)]);
        fixture.Client.Stream = (i, _, _) => i == 0 ? [Call("post", 1), Call("post", 2)] : [new TextContent("done")];
        var ct = TestContext.Current.CancellationToken;
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(ct);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), []);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Changed += () =>
        {
            if (runner.PendingApproval is not { } approval) return;
            if (approval.CallId == "post-1") runner.Decide(approval, ChatApprovalChoice.AllowForSession);
            else second.TrySetResult();
        };
        var sending = runner.SendAsync("Two changes", new());
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await runner.CancelAsync();
        await sending.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(0, writes);
        Assert.Empty(workspace.CurrentSession!.ToolGrants);
    }

    [Theory]
    [InlineData(ChatAccessMode.Default)]
    [InlineData(ChatAccessMode.ReadOnly)]
    public async Task HostCeiling_IsEnforcedByTheBackend(ChatAccessMode maximum)
    {
        using var fixture = new RuntimeFixture(maximum: maximum);
        await using var session = await fixture.Service.CreateSessionAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(maximum, session.AccessMode);
        Assert.Throws<InvalidOperationException>(() => session.SetAccessMode(ChatAccessMode.FullAccess));
        if (maximum == ChatAccessMode.ReadOnly)
            Assert.Throws<InvalidOperationException>(() => session.SetAccessMode(ChatAccessMode.Default));
        var access = new ChatTurnAccess(session);
        var function = access.Admit(Native("post", () => { }), ChatToolDecision.ConfirmUnlessGranted);
        Assert.Null(access.GrantFor("post"));
        if (maximum == ChatAccessMode.ReadOnly) Assert.Null(function);
        else Assert.IsType<ApprovalRequiredAIFunction>(function);
    }

    [Fact]
    public async Task Grants_DoNotMatchAnotherPublicationOrOverrideALaterPolicyChange()
    {
        using var fixture = new RuntimeFixture();
        await using var session = await fixture.Service.CreateSessionAsync(ct: TestContext.Current.CancellationToken);
        var tool = Native("post", () => { });
        const ChatToolDecision ask = ChatToolDecision.ConfirmUnlessGranted;
        session.Remember(new(ToolOrigin.Facade, tool.Entry.Id, tool.Entry.Name));
        Assert.IsType<ApprovalRequiredAIFunction>(new ChatTurnAccess(session).Admit(tool, ask));
        session.Remember(new(tool.Entry.Origin, tool.Entry.Id, tool.Entry.Name));
        Assert.Same(tool.Function, new ChatTurnAccess(session).Admit(tool, ask));
        Assert.Null(new ChatTurnAccess(session).Admit(tool, ChatToolDecision.Deny));
        Assert.IsType<ApprovalRequiredAIFunction>(new ChatTurnAccess(session).Admit(tool, ChatToolDecision.Confirm));
        session.SetAccessMode(ChatAccessMode.ReadOnly);
        Assert.Null(new ChatTurnAccess(session).Admit(tool, ask));
        Assert.Equal(ChatToolDecision.Confirm, ModuleSkillSystemOption.DefaultChatToolPolicy(tool.Entry with { ReadOnly = null }));
        Assert.Equal(ChatToolDecision.Confirm, ModuleSkillSystemOption.DefaultChatToolPolicy(tool.Entry with { Traits = PermissionTraits.Destructive }));
        Assert.Equal(ChatToolDecision.Confirm, ModuleSkillSystemOption.DefaultChatToolPolicy(tool.Entry with { ReadOnly = true, Traits = PermissionTraits.Sensitive }));
        Assert.Null(ToolCatalog.IsReadOnly(OperationIntent.Unspecified));
        Assert.True(ToolCatalog.IsReadOnly(OperationIntent.Query));
        Assert.False(ToolCatalog.IsReadOnly(OperationIntent.Command));
    }

    [Fact]
    public async Task FailedInvocation_LeavesNoGrantOrClaimOfSuccessfulDelegation()
    {
        var attempts = 0;
        using var fixture = new RuntimeFixture(native: [Native("post", () =>
        {
            attempts++;
            throw new InvalidOperationException("Write rejected by the application.");
        })]);
        var ct = TestContext.Current.CancellationToken;
        fixture.Client.Stream = (i, _, _) => i % 2 == 0 ? [Call("post", i)] : [new TextContent("done")];
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(ct);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), []);
        var approvals = 0;
        runner.Changed += () =>
        {
            if (runner.PendingApproval is { } request)
                runner.Decide(request, ++approvals == 1 ? ChatApprovalChoice.AllowForSession : ChatApprovalChoice.Reject);
        };
        await runner.SendAsync("post", new()).WaitAsync(TimeSpan.FromSeconds(5), ct);
        var session = workspace.CurrentSession!;
        Assert.Empty(session.ToolGrants);
        var failed = Assert.Single(session.ExecutionSteps, s => s.Tool?.Name == "post");
        Assert.Equal(ChatExecutionStatus.Failed, failed.Status);
        Assert.Equal(ChatApprovalSource.Once, failed.Tool!.Approval);
        await runner.SendAsync("ask again", new()).WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(2, approvals);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task FullAccess_RechecksCallerAvailabilityEvenForAnExistingGrant()
    {
        var ct = TestContext.Current.CancellationToken;
        var authorizer = Substitute.For<IPermissionAuthorizer>();
        authorizer.EvaluateAvailabilityAsync("orders.write", null, ct).Returns(PermissionAvailability.Denied);
        await using var services = new ServiceCollection().AddSingleton(authorizer).BuildServiceProvider();
        var tool = Native("post", () => { });
        tool = tool with { Entry = tool.Entry with { Permission = "orders.write" } };
        var publication = new Publication(new("assistant", [tool.Entry]), [tool], []);
        var source = new AssistantTools(publication, services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ModuleSkillSystemOption()));
        using var fixture = new RuntimeFixture();
        await using var session = await fixture.Service.CreateSessionAsync(ct: ct);
        session.Remember(new(tool.Entry.Origin, tool.Entry.Id, tool.Entry.Name));
        session.SetAccessMode(ChatAccessMode.FullAccess);
        Assert.Empty(await source.GetAgentToolsAsync(new(), new(session), ct));
        await authorizer.Received(1).EvaluateAvailabilityAsync("orders.write", null, ct);
    }

    [Fact]
    public async Task McpTools_AreNotDiscoveredInReadOnlyAndAlwaysAskInFullAccess()
    {
        var calls = 0;
        var source = new ExternalTools(AIFunctionFactory.Create(() => ++calls, "remote"));
        var ct = TestContext.Current.CancellationToken;
        using var fixture = new RuntimeFixture(extra: new AgentToolsContributor([source]));
        fixture.Client.Stream = (i, _, _) => i switch
        {
            1 or 3 => [Call("remote", i)],
            _ => [new TextContent("done")]
        };
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(ct);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), []);
        await runner.SendAsync("inspect", new() { AccessMode = ChatAccessMode.ReadOnly });
        Assert.Equal(0, source.Discoveries);
        workspace.CurrentSession!.SetAccessMode(ChatAccessMode.FullAccess);
        var requests = new List<ChatApprovalRequestEvent>();
        runner.Changed += () =>
        {
            if (runner.PendingApproval is not { } pending || requests.Contains(pending)) return;
            requests.Add(pending);
            runner.Decide(pending, requests.Count == 1 ? ChatApprovalChoice.AllowOnce : ChatApprovalChoice.Reject);
        };
        await runner.SendAsync("run once", new()).WaitAsync(TimeSpan.FromSeconds(5), ct);
        await runner.SendAsync("ask again", new()).WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Null(runner.Error);
        Assert.Equal(2, requests.Count);
        Assert.All(requests, request => Assert.Null(request.Grant));
        Assert.Empty(workspace.CurrentSession.ToolGrants);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void DynamicAlias_CannotShadowAnApprovedFunction()
    {
        var menu = new ChatToolMenu();
        var options = new ChatOptions
        {
            Tools = [Native("post", () => { }).Function, AIFunctionFactory.Create(() => { }, "post")]
        };
        Assert.Throws<InvalidOperationException>(() => menu.SelectSchemas(options));
    }

    private static FunctionCallContent Call(string name, int id) => new($"{name}-{id}", name, new Dictionary<string, object?>());
    private static PublishedTool Native(string name, Action action, bool? readOnly = false) =>
        new(new("orders." + name, name, ToolOrigin.Operation, "orders", name, ToolDisposition.Published, ReadOnly: readOnly),
            AIFunctionFactory.Create(action, name));

    private sealed class ExternalTools(AIFunction tool) : IAgentToolSource
    {
        internal int Discoveries { get; private set; }

        public Task<IReadOnlyList<AITool>> GetAgentToolsAsync(AgentCapabilityState state, CancellationToken ct)
        {
            Discoveries++;
            return Task.FromResult<IReadOnlyList<AITool>>([tool]);
        }
    }

    private sealed class AdditionalTools(IReadOnlyList<AITool> tools) : AIContextProvider, IAIChatAgentContributor
    {
        public ValueTask ContributeAsync(AIChatAgentContributionContext context, CancellationToken cancellationToken = default)
        {
            context.AddContextProvider(this);
            context.AddToolAutoApprovalRule(_ => ValueTask.FromResult(true));
            return ValueTask.CompletedTask;
        }

        protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new AIContext { Tools = tools });
    }
}
