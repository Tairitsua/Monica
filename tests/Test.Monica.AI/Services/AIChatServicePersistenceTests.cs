using Monica.Testing.Authorization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.AI.Abstractions;
using Monica.AI.Skills;
using Monica.AI.Skills.Services;
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Chat.Abstractions;
using Monica.AI.Chat.Facades;
using Monica.AI.Chat.Models;
using Monica.AI.Chat.Services;
using Monica.AI.Configuration.Models;
using Monica.AI.Facades;
using Monica.AI.Models;
using Monica.AI.Providers.OpenAI;
using Monica.AI.Services;
using Monica.AI.Services.Support;
using Monica.Core.Results;
using Monica.Modules;
using NSubstitute;

namespace Test.Monica.AI.Services;

public sealed partial class AIChatServicePersistenceTests
{
    [Fact]
    public async Task Runner_AttachesEvidenceToTheMatchingCurrentToolAndNeverRewritesAnEarlierTurn()
    {
        using var fixture = new RuntimeFixture([AIFunctionFactory.Create(() => new { id = 3 }, "read_order")]);
        var ct = TestContext.Current.CancellationToken;
        fixture.Client.Stream = (i, _, _) => i % 2 == 0 ? [Call("read_order", i)] : [new TextContent("record")];
        var source = Substitute.For<IChatTurnContextSource>();
        source.CaptureAsync(Arg.Any<ChatSession>(), Arg.Any<AIChatRuntimeContext>(), Arg.Any<CancellationToken>())
            .Returns(AIChatRuntimeContext.Empty);
        string? original = null;
        source.FindEvidenceAsync(Arg.Any<AIChatRuntimeContext>(), Arg.Any<IReadOnlyList<ChatExecutionStep>>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                original ??= call.ArgAt<IReadOnlyList<ChatExecutionStep>>(1).Single(step => step.Tool is not null).Id;
                return ValueTask.FromResult<ChatDestinationLink?>(new("orders", """{"id":3}""", "Order", original));
            });
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(ct);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), [source]);
        await runner.SendAsync("order", new());
        await runner.SendAsync("different order", new());
        Assert.Null(runner.Error);
        var snapshot = await fixture.Service.CreateSnapshotAsync(workspace.CurrentSession!, ct);
        await using var restored = fixture.Service.RestoreSession(snapshot);
        var observations = restored.ExecutionSteps.Where(step => step.Tool is not null).ToArray();
        Assert.Equal(2, observations.Length);
        Assert.Equal(observations[0].Id, observations[0].Tool!.Link?.SourceStepId);
        Assert.Null(observations[1].Tool!.Link);
    }

    [Fact]
    public async Task Runner_FirstSendCreatesOneConversation_AndSubsequentViewsKeepItsTitleAndSettings()
    {
        using var fixture = new RuntimeFixture();
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(TestContext.Current.CancellationToken);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), []);
        var accepted = 0;
        await runner.SendAsync("  ", new(), onAccepted: () => accepted++);
        await runner.SendAsync("test", new("missing"), onAccepted: () => accepted++);
        accepted.Should().Be(0);
        workspace.Sessions.Should().BeEmpty();

        var prefix = new string('x', 49);
        await runner.SendAsync("  " + prefix + "🌍 example  ", new("provider", "model", "First"), onAccepted: () => accepted++);
        var session = workspace.CurrentSession!;
        session.Title.Should().Be(prefix + "...");
        await runner.SendAsync("next", new("missing", "other", "Second"), onAccepted: () => accepted++);
        runner.Error.Should().BeNull();
        workspace.CurrentSession.Should().BeSameAs(session);
        workspace.Sessions.Should().ContainSingle().Which.Title.Should().Be(session.Title);
        session.ModelName.Should().Be("model");
        session.SystemPrompt.Should().Be("First");
        session.Turns.Select(turn => turn.UserMessage.Content).Should().Equal(prefix + "🌍 example", "next");
        accepted.Should().Be(2);
        await runner.EditAsync(session.Turns[1].UserMessage.Id, "edited");
        await runner.RetryAsync(session.Turns[1].AssistantMessage!.Id);
        runner.Error.Should().BeNull();
        session.Turns.Select(turn => turn.UserMessage.Content).Should().Equal(prefix + "🌍 example", "edited");
        session.Title.Should().Be(prefix + "...");
        fixture.Client.Requests.Should().HaveCount(4);
    }

    [Fact]
    public async Task Runner_DeniedOrInvalidInput_DoesNotConsumeTheDraft()
    {
        using var fixture = new RuntimeFixture();
        var ct = TestContext.Current.CancellationToken;
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(ct);
        var allowed = true;
        var facade = fixture.CreateFacade(() => allowed);
        await using var runner = new ChatConversationRunner(workspace, facade, []);
        await runner.SendAsync("first", new());
        var session = workspace.CurrentSession!;
        var accepted = 0;

        allowed = false;
        await runner.SendAsync("keep me", new(), onAccepted: () => accepted++);
        runner.Error.Should().NotBeNullOrEmpty();
        allowed = true;
        var invalid = new ChatUserInput { Parts = [] };
        var results = new List<Result<ChatStreamEvent>>();
        await foreach (var result in facade.SendMessageStreamingAsync(session, invalid, () => accepted++, ct))
            results.Add(result);

        results.Should().ContainSingle().Which.IsFailure().Should().BeTrue();
        accepted.Should().Be(0);
        session.Turns.Should().ContainSingle().Which.UserMessage.Content.Should().Be("first");
        fixture.Client.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Runner_ProviderFailsBeforeFirstToken_AcceptsOnceAfterBeginTurnAndRetainsRetryableHistory()
    {
        using var fixture = new RuntimeFixture();
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(TestContext.Current.CancellationToken);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), []);
        fixture.Client.StreamStartError = new InvalidOperationException("Provider unavailable");
        var accepted = new List<string?>();

        await runner.SendAsync("review", new(), onAccepted: () =>
            accepted.Add(workspace.CurrentSession?.ActiveTurn?.UserMessage.Content));

        accepted.Should().Equal("review");
        var session = workspace.CurrentSession!;
        var failed = session.Turns.Should().ContainSingle().Which;
        failed.Status.Should().Be(ChatExecutionStatus.Failed);
        fixture.Client.StreamStartError = null;
        await runner.RetryAsync(failed.AssistantMessage!.Id);
        session.Turns.Should().ContainSingle().Which.Status.Should().Be(ChatExecutionStatus.Completed);
        session.Turns.Single().UserMessage.Content.Should().Be("review");
        accepted.Should().Equal("review");
    }

    [Fact]
    public async Task Runner_UsesStagedFileNameForTheFirstTitleAndOwnsInputBeforeClearingTheDraft()
    {
        using var fixture = new RuntimeFixture();
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(TestContext.Current.CancellationToken);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), []);
        var session = await runner.CreateSessionAsync(new(Title: "New"), TestContext.Current.CancellationToken);
        var image = new ChatAttachmentReference { Id = "image", FileName = "photo.png", MediaType = "image/png", Size = 3, Kind = ChatAttachmentKind.Image };
        fixture.Attachments.ReadAsync(Arg.Any<ChatHistoryPartition>(), session!.SessionId, image.Id, Arg.Any<CancellationToken>())
            .Returns(new ChatAttachmentData(image, [1, 2, 3]));
        var draft = new List<ChatAttachmentReference> { image };

        await runner.SendAsync(" ", new(), draft, draft.Clear);

        runner.Error.Should().BeNull();
        draft.Should().BeEmpty();
        session.Title.Should().Be(image.FileName);
        session.Turns.Single().UserMessage.Parts.Single().Attachment.Should().Be(image);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Runner_ParallelApprovals_WaitForAllDecisionsOrCancelTheWholeBatch(bool cancel)
    {
        var executed = new List<string>();
        var create = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => executed.Add("create"), "create"));
        var close = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => executed.Add("close"), "close"));
        using var fixture = new RuntimeFixture([create, close]);
        fixture.Client.Stream = (index, _, _) => index == 0
            ? [new FunctionCallContent("first", "create", new Dictionary<string, object?>()),
                new FunctionCallContent("second", "close", new Dictionary<string, object?>())]
            : [new TextContent("done")];
        var ct = TestContext.Current.CancellationToken;
        await using var workspace = fixture.CreateWorkspace();
        await workspace.InitializeAsync(ct);
        var source = Substitute.For<IChatTurnContextSource>();
        source.CaptureAsync(Arg.Any<ChatSession>(), Arg.Any<AIChatRuntimeContext>(), Arg.Any<CancellationToken>())
            .Returns(AIChatRuntimeContext.Empty);
        await using var runner = new ChatConversationRunner(workspace, fixture.CreateFacade(), [source]);
        var first = new TaskCompletionSource<ChatApprovalRequestEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ChatApprovalRequestEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Changed += () =>
        {
            if (runner.PendingApproval is { } pending)
                (pending.CallId == "first" ? first : second).TrySetResult(pending);
        };

        var send = runner.SendAsync("Review both", new());
        var accepted = await first.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        runner.PendingApproval.Should().BeSameAs(accepted);
        runner.Decide(accepted, ChatApprovalChoice.AllowOnce);
        var remaining = await second.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        runner.PendingApproval.Should().BeSameAs(remaining);
        executed.Should().BeEmpty();
        fixture.Client.Requests.Should().ContainSingle();
        runner.Decide(accepted, ChatApprovalChoice.AllowOnce);
        if (cancel) await runner.CancelAsync();
        else runner.Decide(remaining, ChatApprovalChoice.Reject);
        await send.WaitAsync(TimeSpan.FromSeconds(5), ct);

        runner.Error.Should().BeNull();
        runner.PendingApproval.Should().BeNull();
        runner.IsRunning.Should().BeFalse();
        if (cancel) executed.Should().BeEmpty();
        else executed.Should().Equal("create");
        workspace.CurrentSession!.Turns.Single().Status.Should().Be(cancel ? ChatExecutionStatus.Cancelled : ChatExecutionStatus.Completed);
        fixture.Client.Requests.Should().HaveCount(cancel ? 1 : 2);
        await source.Received(1).CaptureAsync(Arg.Any<ChatSession>(), Arg.Any<AIChatRuntimeContext>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ContinueApprovals_WhenSessionIsBusy_ShouldKeepSingleDecisionAvailableExactlyOnce()
    {
        var invoked = 0;
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => ++invoked, "write"));
        using var fixture = new RuntimeFixture([tool]);
        fixture.Client.Stream = (index, _, _) => index == 0
            ? [new FunctionCallContent("call", "write", new Dictionary<string, object?>())] : [new TextContent("done")];
        var facade = fixture.CreateFacade();
        var ct = TestContext.Current.CancellationToken;
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: ct);
        ChatApprovalRequestEvent? pending = null;
        await foreach (var result in facade.SendMessageStreamingAsync(session, "Write", ct))
            if (result.Data is ChatApprovalRequestEvent approval) pending = approval;
        ChatApprovalDecision[] decisions = [new(pending!.ApprovalId, ChatApprovalChoice.AllowOnce)];

        using (session.BeginOperation())
            (await ResumeAsync()).Should().BeFalse();
        session.ActiveTurn!.Status.Should().Be(ChatExecutionStatus.AwaitingApproval);
        invoked.Should().Be(0);
        (await ResumeAsync()).Should().BeTrue();
        (await ResumeAsync()).Should().BeFalse();
        invoked.Should().Be(1);
        fixture.Client.Requests.Should().HaveCount(2);

        async Task<bool> ResumeAsync()
        {
            await foreach (var result in facade.ContinueApprovalsAsync(session, decisions, ct))
                if (result.IsFailure()) return false;
            return true;
        }
    }

    [Fact]
    public async Task Context_WhenModelCapacityIsUnknown_ShouldUseFallbackWithoutInventingMetadata()
    {
        using var fixture = new RuntimeFixture();
        var model = new LLMModelInfo { ModelName = "model" };
        fixture.Models = [model];
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);

        session.ContextUsage.ContextWindow.Should().Be(262144);
        session.ContextUsage.ContextWindowSource.Should().Be(ChatContextCapacitySource.Default);
        session.Settings.ContextWindow.Should().BeNull();
        model.ContextWindow.Should().BeNull();
        await fixture.Service.SendMessageAsync(session, "Remember this message", TestContext.Current.CancellationToken);
        session.ExecutionSteps.Single().Request!.Settings.ContextWindow.Should().Be(262144);

        var snapshot = await fixture.Service.CreateSnapshotAsync(session, TestContext.Current.CancellationToken);
        await using var restored = fixture.Service.RestoreSession(
            JsonSerializer.Deserialize<ChatSessionSnapshot>(JsonSerializer.Serialize(snapshot))!);

        restored.ContextUsage.ContextWindow.Should().Be(262144);
        restored.ContextUsage.ContextWindowSource.Should().Be(ChatContextCapacitySource.Default);
        restored.Settings.ContextWindow.Should().BeNull();
        restored.Turns.Should().ContainSingle();
    }

    [Fact]
    public async Task Context_WhenModelOrOverrideChanges_ShouldRefreshCapacityAndItsSource()
    {
        using var fixture = new RuntimeFixture();
        fixture.Models = [.. fixture.Models, new LLMModelInfo { ModelName = "unknown" }];
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        session.ContextUsage.ContextWindowSource.Should().Be(ChatContextCapacitySource.Model);

        fixture.Service.UpdateSettings(session, session.Settings with { ModelName = "unknown" });
        session.ContextUsage.ContextWindow.Should().Be(262144);
        session.ContextUsage.ContextWindowSource.Should().Be(ChatContextCapacitySource.Default);
        fixture.Service.UpdateSettings(session, session.Settings with { ContextWindow = 65536 });
        session.ContextUsage.ContextWindow.Should().Be(65536);
        session.ContextUsage.ContextWindowSource.Should().Be(ChatContextCapacitySource.Conversation);

        fixture.Models = [new LLMModelInfo { ModelName = "unknown", ContextWindow = 524288 }];
        fixture.Service.UpdateSettings(session, session.Settings with { ContextWindow = null });
        session.ContextUsage.ContextWindow.Should().Be(524288);
        session.ContextUsage.ContextWindowSource.Should().Be(ChatContextCapacitySource.Model);
        session.Settings.ContextWindow.Should().BeNull();
    }

    [Fact]
    public async Task Restore_WhenProviderIsUnavailable_ShouldRecalculateFallbackOrExplicitCapacity()
    {
        using var fixture = new RuntimeFixture();
        var snapshot = Conversation(1) with
        {
            Settings = new ChatSessionSettings("unavailable", "model"),
            ContextUsage = new ChatContextUsage { ContextWindow = 100000, ContextWindowSource = ChatContextCapacitySource.Model }
        };
        await using var restored = fixture.Service.RestoreSession(snapshot);
        restored.ContextUsage.ContextWindow.Should().Be(262144);
        restored.ContextUsage.ContextWindowSource.Should().Be(ChatContextCapacitySource.Default);
        restored.Settings.ContextWindow.Should().BeNull();

        await using var explicitCapacity = fixture.Service.RestoreSession(snapshot with
        {
            Settings = snapshot.Settings with { ContextWindow = 65536 }
        });
        explicitCapacity.ContextUsage.ContextWindow.Should().Be(65536);
        explicitCapacity.ContextUsage.ContextWindowSource.Should().Be(ChatContextCapacitySource.Conversation);
    }

    [Fact]
    public async Task Settings_WhenOutputBudgetExhaustsFallbackCapacity_ShouldRejectWithoutChangingChoices()
    {
        using var fixture = new RuntimeFixture();
        fixture.Models = [new LLMModelInfo { ModelName = "model" }];
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        var original = session.Settings;

        var change = () => fixture.Service.UpdateSettings(session, original with { MaxOutputTokens = 262144 });

        change.Should().Throw<ArgumentException>();
        session.Settings.Should().Be(original);
        session.ContextUsage.ContextWindowSource.Should().Be(ChatContextCapacitySource.Default);
        session.ContextUsage.ReservedOutputTokens.Should().BeNull();
    }

    [Fact]
    public async Task Settings_WhenModelChanges_ShouldRefreshCapacityAndUseNewRequestSnapshot()
    {
        using var fixture = new RuntimeFixture();
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        session.ContextUsage.ContextWindow.Should().Be(100000);
        session.ContextUsage.ReservedOutputTokens.Should().BeNull();
        await fixture.Service.SendMessageAsync(session, "First", TestContext.Current.CancellationToken);
        fixture.Service.UpdateSettings(session, session.Settings with { ModelName = "other", ReasoningLevel = "deep", MaxOutputTokens = 500 });
        session.ContextUsage.ContextWindow.Should().Be(20000);
        session.ContextUsage.ReservedOutputTokens.Should().Be(500);
        session.ContextUsage.LastRequestInputTokens.Should().BeNull();

        await fixture.Service.SendMessageAsync(session, "Second", TestContext.Current.CancellationToken);

        fixture.Client.Requests.Last().Options!.ModelId.Should().Be("other");
        fixture.Client.Requests.Last().Options!.Reasoning!.Effort.Should().Be(ReasoningEffort.High);
        session.ExecutionSteps.Last().Request!.Settings.ModelName.Should().Be("other");
        session.ExecutionSteps.First().Request!.Settings.ModelName.Should().Be("model");
        fixture.ReleasedLeases.Should().Be(2);
    }

    [Fact]
    public async Task Settings_WhenOutputBudgetExceedsNewModelCapacity_ShouldLeavePreviousChoicesIntact()
    {
        using var fixture = new RuntimeFixture();
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        var settings = session.Settings;
        var usage = session.ContextUsage;

        var change = () => fixture.Service.UpdateSettings(session,
            settings with { ModelName = "other", MaxOutputTokens = 30000 });

        change.Should().Throw<ArgumentException>();
        session.Settings.Should().Be(settings);
        session.ContextUsage.Should().Be(usage);
    }

    [Fact]
    public async Task Settings_WhenOutputBudgetExceedsSupportedMaximum_ShouldLeavePreviousChoicesIntact()
    {
        using var fixture = new RuntimeFixture();
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        fixture.Service.UpdateSettings(session, session.Settings with { MaxOutputTokens = 8192 });
        var settings = session.Settings;
        var usage = session.ContextUsage;

        var change = () => fixture.Service.UpdateSettings(session, settings with { MaxOutputTokens = 8193 });

        change.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*maximum of 8192 tokens*");
        session.Settings.Should().Be(settings);
        session.ContextUsage.Should().Be(usage);
        session.ContextUsage.ReservedOutputTokens.Should().Be(8192);
        fixture.Service.UpdateSettings(session, session.Settings with { MaxOutputTokens = null });
        session.ContextUsage.ReservedOutputTokens.Should().BeNull();
    }

    [Fact]
    public async Task Send_WhenHostLowersModelOutputMaximum_ShouldRejectTheNextRequestBeforeProviderInvocation()
    {
        using var fixture = new RuntimeFixture();
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        fixture.Service.UpdateSettings(session, session.Settings with { MaxOutputTokens = 4096 });
        await fixture.Service.SendMessageAsync(session, "First", TestContext.Current.CancellationToken);
        fixture.Client.Requests.Single().Options!.MaxOutputTokens.Should().Be(4096);
        fixture.Models = [new LLMModelInfo { ModelName = "model", ContextWindow = 100000, MaxOutputTokens = 2048 }];

        var send = () => fixture.Service.SendMessageAsync(session, "Second", TestContext.Current.CancellationToken);

        await send.Should().ThrowAsync<ArgumentOutOfRangeException>().WithMessage("*maximum of 2048 tokens*");
        fixture.Client.Requests.Should().ContainSingle();
        session.Turns.Last().Status.Should().Be(ChatExecutionStatus.Failed);
        session.IsRuntimeActive.Should().BeFalse();
        fixture.ReleasedLeases.Should().Be(2);
        session.Settings.MaxOutputTokens.Should().Be(4096);
    }

    [Fact]
    public async Task Replay_WhenReasoningHasProviderSignature_ShouldRetainOriginalOnlyForItsModel()
    {
        using var fixture = new RuntimeFixture();
        fixture.Client.Stream = (index, _, _) => index == 0
            ? [new TextReasoningContent("Original reasoning")
                {
                    AdditionalProperties = new AdditionalPropertiesDictionary { ["reasoningItemId"] = "reasoning-1" }
                },
                new TextReasoningContent(null) { ProtectedData = "signed-provider-payload" },
                new TextContent("First answer")]
            : [new TextContent("Continued")];
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        await fixture.Service.SendMessageAsync(session, "First", TestContext.Current.CancellationToken);
        var snapshot = await fixture.Service.CreateSnapshotAsync(session, TestContext.Current.CancellationToken);
        snapshot.ExecutionSteps.Single().Request!.Output.Should().OnlyContain(part => part.ProtectedData == null);
        await using var restored = fixture.Service.RestoreSession(JsonSerializer.Deserialize<ChatSessionSnapshot>(JsonSerializer.Serialize(snapshot))!);

        await fixture.Service.SendMessageAsync(restored, "Second", TestContext.Current.CancellationToken);

        var replayed = fixture.Client.Requests.Last().Messages.SelectMany(message => message.Contents).OfType<TextReasoningContent>()
            .Should().ContainSingle().Which;
        replayed.Text.Should().Be("Original reasoning");
        replayed.ProtectedData.Should().Be("signed-provider-payload");
        replayed.AdditionalProperties!["reasoningItemId"].Should().Be("reasoning-1");
        fixture.Service.UpdateSettings(restored, restored.Settings with { ModelName = "other" });
        await fixture.Service.SendMessageAsync(restored, "Third", TestContext.Current.CancellationToken);
        fixture.Client.Requests.Last().Messages.SelectMany(message => message.Contents).OfType<TextReasoningContent>().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replay_WhenReasoningCrossesToolLoopAndSnapshot_ShouldRetainObservedFormat(bool nativeField)
    {
        var tool = AIFunctionFactory.Create(() => "cloudy", "weather");
        using var fixture = new RuntimeFixture([tool], inner => new TaggedReasoningChatClient(inner));
        fixture.Client.Stream = (index, _, _) => index switch
        {
            0 => [.. Reasoning("Before tool"), new FunctionCallContent("weather-call", "weather", new Dictionary<string, object?>())],
            1 => [.. Reasoning("After tool"), new TextContent("The weather is cloudy.")],
            _ => [new TextContent("Continued")]
        };
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        await fixture.Service.SendMessageAsync(session, "Weather?", TestContext.Current.CancellationToken);
        var expectedFormat = nativeField ? ChatReasoningFormat.NATIVE_FIELD : ChatReasoningFormat.THINK_TAGS;
        var inLoop = fixture.Client.Requests[1].Messages.SelectMany(message => message.Contents).OfType<TextReasoningContent>();
        inLoop.Should().ContainSingle().Which.Text.Should().Be("Before tool");
        inLoop.Select(ChatReasoningFormat.Read).Should().OnlyContain(format => format == expectedFormat);
        session.Turns.Single().AssistantMessage!.Content.Should().Be("The weather is cloudy.");

        var snapshot = await fixture.Service.CreateSnapshotAsync(session, TestContext.Current.CancellationToken);
        var durable = JsonSerializer.Deserialize<ChatSessionSnapshot>(JsonSerializer.Serialize(snapshot))!;
        durable.ContextMessages.SelectMany(message => message.Parts).Where(part => part.Kind == ChatContentKind.Reasoning)
            .Should().HaveCount(2).And.OnlyContain(part => part.ReasoningFormat == expectedFormat);
        await using var restored = fixture.Service.RestoreSession(durable);
        await fixture.Service.SendMessageAsync(restored, "Continue", TestContext.Current.CancellationToken);

        var replayed = fixture.Client.Requests.Last().Messages.SelectMany(message => message.Contents).OfType<TextReasoningContent>().ToArray();
        replayed.Select(content => content.Text).Should().Equal("Before tool", "After tool");
        replayed.Select(ChatReasoningFormat.Read).Should().OnlyContain(format => format == expectedFormat);
        fixture.Service.UpdateSettings(restored, restored.Settings with { ModelName = "other" });
        await fixture.Service.SendMessageAsync(restored, "Switch model", TestContext.Current.CancellationToken);
        fixture.Client.Requests.Last().Messages.SelectMany(message => message.Contents).OfType<TextReasoningContent>().Should().BeEmpty();

        AIContent[] Reasoning(string text)
        {
            if (nativeField)
            {
                var content = new TextReasoningContent(text);
                OpenAIChatProtocol.MarkNativeReasoning([content]);
                return [content];
            }
            return [new TextContent("<thi"), new TextContent("nk>" + text + "</th"), new TextContent("ink>")];
        }
    }

    [Fact]
    public async Task Dispose_WhenProviderStillStreaming_ShouldCancelAndAwaitOwnedOperation()
    {
        using var fixture = new RuntimeFixture();
        fixture.Client.WaitAfterFirstContent = true;
        var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consuming = Task.Run(async () =>
        {
            await foreach (var update in fixture.Service.SendMessageStreamingAsync(session, "Start", TestContext.Current.CancellationToken))
                if (update is ChatTextDeltaEvent) received.TrySetResult();
        }, TestContext.Current.CancellationToken);
        await received.Task.WaitAsync(TestContext.Current.CancellationToken);

        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await consuming;

        session.IsBusy.Should().BeFalse();
        session.Turns.Single().Status.Should().Be(ChatExecutionStatus.Cancelled);
        session.Turns.Single().ErrorMessages.Should().BeEmpty();
        session.ExecutionSteps.Single().Status.Should().Be(ChatExecutionStatus.Cancelled);
        fixture.ReleasedLeases.Should().Be(1);
    }

    [Fact]
    public async Task Send_WhenHistoryContainsTools_ShouldReplayCompletePairsFromStableMessages()
    {
        using var fixture = new RuntimeFixture();
        var snapshot = Conversation(1);
        var call = new ChatContentPart { Kind = ChatContentKind.ToolCall, CallId = "old-call", ToolName = "lookup", Data = JsonSerializer.SerializeToElement(new { city = "Paris" }) };
        var result = new ChatContentPart { Kind = ChatContentKind.ToolResult, CallId = "old-call", Text = "sunny" };
        snapshot = snapshot with { ContextMessages = [snapshot.ContextMessages[0],
            new ChatContextMessage { TurnId = "turn-0", Role = AIChatRole.Assistant, Parts = [call] },
            new ChatContextMessage { TurnId = "turn-0", Role = AIChatRole.Tool, Parts = [result] }, snapshot.ContextMessages[1]] };
        await using var session = fixture.Service.RestoreSession(snapshot);

        var answer = await fixture.Service.SendMessageAsync(session, "Continue", TestContext.Current.CancellationToken);

        answer.Should().Be("answer");
        fixture.Client.Requests.Single().Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>()
            .Should().ContainSingle().Which.CallId.Should().Be("old-call");
        fixture.Client.Requests.Single().Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>()
            .Should().ContainSingle().Which.CallId.Should().Be("old-call");
        session.IsRuntimeActive.Should().BeFalse();
        fixture.ReleasedLeases.Should().Be(1);
        fixture.Client.DisposeCount.Should().Be(0);
    }

    [Fact]
    public async Task Send_WhenToolLoopHasTwoAnonymousResponses_ShouldRecordEachProviderCallAndToolInOrder()
    {
        var tool = AIFunctionFactory.Create((string city) => $"Weather in {city}", "weather");
        using var fixture = new RuntimeFixture([tool]);
        fixture.Client.Stream = (index, _, _) => index == 0
            ? [new TextReasoningContent("Find weather."), new FunctionCallContent("weather-call", "weather", new Dictionary<string, object?> { ["city"] = "Paris" })]
            : [new TextContent("It is sunny.")];
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);

        var events = new List<ChatStreamEvent>();
        await foreach (var update in fixture.Service.SendMessageStreamingAsync(session, "Weather?", TestContext.Current.CancellationToken)) events.Add(update);

        session.ExecutionSteps.Select(step => step.Kind).Should().Equal(ChatExecutionStepKind.ModelRequest, ChatExecutionStepKind.Tool, ChatExecutionStepKind.ModelRequest);
        session.ExecutionSteps.Select(step => step.Status).Should().OnlyContain(status => status == ChatExecutionStatus.Completed);
        session.ExecutionSteps[0].Request!.Usage!.InputTokens.Should().Be(10);
        session.ExecutionSteps[2].Request!.Usage!.InputTokens.Should().Be(11);
        session.ExecutionSteps[2].Request!.Usage!.CachedInputTokens.Should().BeNull();
        session.ExecutionSteps[0].Request!.TimeToFirstToken.Should().NotBeNull();
        session.ExecutionSteps[0].Request!.Tools.Single().Name.Should().Be("weather");
        session.Turns.Single().AssistantMessage!.Content.Should().Be("It is sunny.");
        session.Turns.Single().AssistantMessage!.Parts.Select(part => part.Kind).Should().ContainInOrder(
            ChatContentKind.Reasoning, ChatContentKind.ToolCall, ChatContentKind.ToolResult, ChatContentKind.Text);
        events.OfType<ChatStepChangedEvent>().Should().NotBeEmpty();
        var durable = await fixture.Service.CreateSnapshotAsync(session, TestContext.Current.CancellationToken);
        await using var restored = fixture.Service.RestoreSession(JsonSerializer.Deserialize<ChatSessionSnapshot>(JsonSerializer.Serialize(durable))!);
        restored.ExecutionSteps.Should().HaveCount(3);
        restored.ExecutionSteps[1].Tool!.Result.Should().Contain("Paris");
    }

    [Fact]
    public async Task Send_WhenCancelledAfterText_ShouldRetainPartialOutputAndReleaseLease()
    {
        using var fixture = new RuntimeFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        fixture.Client.WaitAfterFirstContent = true;
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: cancellation.Token);
        ChatCompletedEvent? completed = null;
        await foreach (var update in fixture.Service.SendMessageStreamingAsync(session, "Start", cancellation.Token))
        {
            if (update is ChatTextDeltaEvent) cancellation.Cancel();
            if (update is ChatCompletedEvent terminal) completed = terminal;
        }

        completed.Should().Be(new ChatCompletedEvent(WasCancelled: true, AwaitingApproval: false));
        session.Turns.Single().Status.Should().Be(ChatExecutionStatus.Cancelled);
        session.Turns.Single().ErrorMessages.Should().BeEmpty();
        session.Turns.Single().AssistantMessage!.Content.Should().Be("answer");
        session.ExecutionSteps.Single().Status.Should().Be(ChatExecutionStatus.Cancelled);
        fixture.ReleasedLeases.Should().Be(1);
        session.IsRuntimeActive.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_WhenApprovalIsPaused_ShouldTerminateTurnWithoutInvokingToolOrModel(bool dispose)
    {
        var invoked = false;
        var tool = new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => { invoked = true; return "done"; }, "write"));
        using var fixture = new RuntimeFixture([tool]);
        fixture.Client.Stream = (_, _, _) => [new FunctionCallContent("approval-call", "write", new Dictionary<string, object?>())];
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        await foreach (var _ in fixture.Service.SendMessageStreamingAsync(session, "Write", TestContext.Current.CancellationToken)) { }
        session.ActiveTurn!.Status.Should().Be(ChatExecutionStatus.AwaitingApproval);
        fixture.ReleasedLeases.Should().Be(0);
        var turn = session.Turns.Single();
        var retry = () => session.RewindForRetry(turn.AssistantMessage!.Id);
        var edit = () => session.RewindForEdit(turn.UserMessage.Id, "Edited");
        retry.Should().Throw<InvalidOperationException>().WithMessage("*pending approval*");
        edit.Should().Throw<InvalidOperationException>().WithMessage("*pending approval*");
        session.Turns.Should().ContainSingle().Which.Should().BeSameAs(turn);

        if (dispose) await session.DisposeAsync();
        else await fixture.Service.CancelAsync(session);

        session.ActiveTurn.Should().BeNull();
        session.Turns.Single().Status.Should().Be(ChatExecutionStatus.Cancelled);
        session.IsRuntimeActive.Should().BeFalse();
        invoked.Should().BeFalse();
        fixture.Client.Requests.Should().ContainSingle();
        fixture.ReleasedLeases.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Send_WhenProviderCancelsIndependently_ShouldReportFailureAndCloseTurn(bool beforeEnumeration)
    {
        using var fixture = new RuntimeFixture();
        var error = new TaskCanceledException(
            "Provider stopped: test-api-key", null, new CancellationToken(canceled: true));
        if (beforeEnumeration) fixture.Client.StreamStartError = error;
        else fixture.Client.Stream = (_, _, _) => throw error;
        var facade = fixture.CreateFacade();
        var ct = TestContext.Current.CancellationToken;
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: ct);

        var events = new List<Result<ChatStreamEvent>>();
        await foreach (var result in facade.SendMessageStreamingAsync(session, "Hello", ct)) events.Add(result);

        const string message = "Provider stopped: [REDACTED]";
        var failure = events[^1];
        failure.Status.Should().Be(ResultStatus.BadRequest);
        failure.Message.Should().Be("Chat execution failed.");
        failure.Data.Should().BeNull();
        events.Should().NotContain(item => item.Data is ChatCompletedEvent);
        var turn = session.Turns.Single();
        turn.Status.Should().Be(ChatExecutionStatus.Failed);
        turn.ErrorMessages.Single().Content.Should().Be(message);
        turn.AssistantMessage!.IsStreaming.Should().BeFalse();
        var step = session.ExecutionSteps.Single();
        step.Status.Should().Be(ChatExecutionStatus.Failed);
        step.Error.Should().Be(message);
        events.Select(item => item.Data).OfType<ChatStepChangedEvent>().Last().Step.Should().Be(step);
        fixture.ReleasedLeases.Should().Be(1);
    }

    [Fact]
    public async Task Send_WhenProviderKeyAppearsInFailure_ShouldRedactStreamAndDurableFailure()
    {
        using var fixture = new RuntimeFixture();
        fixture.Client.Stream = (_, _, _) => throw new InvalidOperationException("Incorrect API key provided: test-api-key");
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        var action = async () => await fixture.Service.SendMessageAsync(session, "Hello", TestContext.Current.CancellationToken);

        var failure = await action.Should().ThrowAsync<InvalidOperationException>();
        failure.Which.Message.Should().NotContain("test-api-key");
        JsonSerializer.Serialize(await fixture.Service.CreateSnapshotAsync(session, TestContext.Current.CancellationToken))
            .Should().NotContain("test-api-key");
    }

    [Fact]
    public async Task Send_WhenValidationEchoesInput_ShouldBoundLiveAndRestoredErrors()
    {
        const string summary = "HTTP 400 (Bad Request). Parameter body.input. 248 validation errors";
        var echoed = $"{summary}: {{'type': 'string_type', 'input': 'private conversation data:image/png;base64,{new string('A', 200_000)}'}}";
        using var fixture = new RuntimeFixture();
        fixture.Client.Stream = (_, _, _) => throw new InvalidOperationException(echoed);
        var ct = TestContext.Current.CancellationToken;
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: ct);

        var run = () => fixture.Service.SendMessageAsync(session, "Inspect this", ct);

        await run.Should().ThrowAsync<InvalidOperationException>().WithMessage(summary + "…");
        session.Turns.Single().ErrorMessages.Single().Content.Should().Be(summary + "…");
        session.ExecutionSteps.Single().Error.Should().Be(summary + "…");

        var snapshot = await fixture.Service.CreateSnapshotAsync(session, ct);
        var oldTurn = snapshot.Turns.Single();
        var oldError = oldTurn.ErrorMessages.Single() with { Parts = [ChatContentPart.FromText(echoed)] };
        await using var restored = fixture.Service.RestoreSession(snapshot with
        {
            Turns = [oldTurn with { ErrorMessages = [oldError] }],
            ExecutionSteps = [snapshot.ExecutionSteps.Single() with { Error = echoed }]
        });

        restored.Turns.Single().ErrorMessages.Single().Content.Should().Be(summary + "…");
        restored.ExecutionSteps.Single().Error.Should().Be(summary + "…");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tool_WhenItThrowsOrReturnsAnError_ShouldRecordFailureAndRedactBeforeReplay(bool returnsError)
    {
        var failure = new InvalidOperationException("Incorrect API key provided: test-api-key");
        var tool = returnsError
            ? AIFunctionFactory.Create(() => ToolInvocationErrorResult.Create("fail", null, failure), "fail")
            : AIFunctionFactory.Create((Func<string>)(() => throw failure), "fail");
        using var fixture = new RuntimeFixture([tool]);
        fixture.Client.Stream = (index, _, _) => index == 0
            ? [new FunctionCallContent("failed-call", "fail", new Dictionary<string, object?>())]
            : [new TextContent("The lookup failed.")];
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        var events = new List<ChatStreamEvent>();

        await foreach (var update in fixture.Service.SendMessageStreamingAsync(session, "Look up", TestContext.Current.CancellationToken)) events.Add(update);

        var step = session.ExecutionSteps.Single(item => item.Kind == ChatExecutionStepKind.Tool);
        step.Status.Should().Be(ChatExecutionStatus.Failed);
        step.Error.Should().Contain("[REDACTED]").And.NotContain("test-api-key");
        events.OfType<ChatToolEvent>().Should().Contain(item => item.Status == ChatToolEventStatus.Failed);
        JsonSerializer.Serialize(await fixture.Service.CreateSnapshotAsync(session, TestContext.Current.CancellationToken))
            .Should().NotContain("test-api-key");
        var replay = fixture.Client.Requests.Last().Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Single();
        JsonSerializer.Serialize(replay.Result).Should().NotContain("test-api-key");
    }

    [Fact]
    public async Task Send_WhenFirstContentArrives_ShouldPublishLiveLedgerBeforeRequestCompletion()
    {
        using var fixture = new RuntimeFixture();
        fixture.Client.WaitAfterFirstContent = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: cancellation.Token);
        var observed = false;
        await foreach (var update in fixture.Service.SendMessageStreamingAsync(session, "Start", cancellation.Token))
        {
            if (update is ChatStepChangedEvent { Step.Status: ChatExecutionStatus.Running, Step.Request.Output.Count: > 0 } live)
            {
                live.Step.Request!.Output.Single().Text.Should().Be("answer");
                session.ExecutionSteps.Single().Request!.Output.Single().Text.Should().Be("answer");
                observed = true;
                cancellation.Cancel();
            }
        }
        observed.Should().BeTrue();
    }

    [Fact]
    public async Task Compact_WhenSuccessful_ShouldRetainRecentWholeTurnsAndOriginalTranscript()
    {
        using var fixture = new RuntimeFixture();
        var snapshot = Conversation(6);
        await using var session = fixture.Service.RestoreSession(snapshot);

        var result = await fixture.Service.CompactAsync(session, TestContext.Current.CancellationToken);

        result.Applied.Should().BeTrue();
        result.AfterTokens.Should().BeLessThan(result.BeforeTokens);
        session.Turns.Should().HaveCount(6);
        session.ContextMessages.Should().HaveCount(5);
        session.ContextMessages[0].IsSummary.Should().BeTrue();
        session.ContextMessages.Skip(1).Select(message => message.TurnId).Distinct().Should().Equal("turn-4", "turn-5");
        session.ExecutionSteps[1].Request!.Settings.MaxOutputTokens.Should().Be(2048);
        session.ExecutionSteps[1].Request!.IsCompaction.Should().BeTrue();
        var retry = session.RewindForRetry("assistant-2");
        retry.Text.Should().Be(snapshot.Turns[2].UserMessage.Content);
        session.ContextMessages.Should().HaveCount(4);
        session.ContextMessages.Should().OnlyContain(message => !message.IsSummary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Compact_WhenProviderFails_ShouldKeepOriginalContextAndRecordFailure(bool providerCancelled)
    {
        using var fixture = new RuntimeFixture();
        fixture.Client.SummaryError = providerCancelled
            ? new OperationCanceledException("summary unavailable")
            : new InvalidOperationException("summary unavailable");
        var snapshot = Conversation(6);
        await using var session = fixture.Service.RestoreSession(snapshot);

        var action = async () => await fixture.Service.CompactAsync(session, TestContext.Current.CancellationToken);

        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("summary unavailable");
        session.ContextMessages.Should().BeEquivalentTo(snapshot.ContextMessages);
        session.Turns.Should().HaveCount(6);
        session.ExecutionSteps.Select(step => step.Kind).Should().Equal(ChatExecutionStepKind.Compaction, ChatExecutionStepKind.ModelRequest);
        session.ExecutionSteps.Should().OnlyContain(step => step.Status == ChatExecutionStatus.Failed);
    }

    [Fact]
    public async Task Compact_WhenNoOlderTurns_ShouldRecordNoOpWithoutProviderRequest()
    {
        using var fixture = new RuntimeFixture();
        await using var session = fixture.Service.RestoreSession(Conversation(1));
        var result = await fixture.Service.CompactAsync(session, TestContext.Current.CancellationToken);
        result.Applied.Should().BeFalse();
        session.ExecutionSteps.Should().ContainSingle().Which.Kind.Should().Be(ChatExecutionStepKind.Compaction);
        fixture.Client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_WhenContextNearLimit_ShouldCompactBeforeActualModelRequest()
    {
        using var fixture = new RuntimeFixture();
        var snapshot = Conversation(6);
        await using var session = fixture.Service.RestoreSession(snapshot with
        {
            Settings = snapshot.Settings with { ContextWindow = 1000, AutomaticCompaction = true }
        });

        await fixture.Service.SendMessageAsync(session, "Continue", TestContext.Current.CancellationToken);

        session.ExecutionSteps[0].Kind.Should().Be(ChatExecutionStepKind.Compaction);
        session.ExecutionSteps[0].Compaction!.Automatic.Should().BeTrue();
        var modelInput = fixture.Client.Requests.Last().Messages;
        modelInput.Should().Contain(message => message.Text.Contains("Summary of earlier conversation", StringComparison.Ordinal));
        modelInput.Should().NotContain(message => message.Text == snapshot.Turns[0].UserMessage.Content);
        session.Turns.Should().HaveCount(7);
    }

    [Fact]
    public async Task Send_WhenImagesAndDocumentsProvided_ShouldUseCanonicalBytesAndKeepOrderedReferences()
    {
        using var fixture = new RuntimeFixture();
        var image = new ChatAttachmentReference { Id = "image", FileName = "photo.png", MediaType = "image/png", Size = 3, Kind = ChatAttachmentKind.Image };
        var document = new ChatAttachmentReference { Id = "doc", FileName = "notes.md", MediaType = "text/markdown", Size = 4, Kind = ChatAttachmentKind.Document, HasExtractedText = true };
        fixture.Attachments.ReadAsync(Arg.Any<ChatHistoryPartition>(), Arg.Any<string>(), "image", Arg.Any<CancellationToken>())
            .Returns(new ChatAttachmentData(image, [1, 2, 3]));
        fixture.Attachments.ReadAsync(Arg.Any<ChatHistoryPartition>(), Arg.Any<string>(), "doc", Arg.Any<CancellationToken>())
            .Returns(new ChatAttachmentData(document, [1, 2, 3, 4], "document facts"));
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        session.BindPartition(new ChatHistoryPartition("user/workspace"));
        var input = new ChatUserInput { Parts = [ChatContentPart.FromText("Inspect"), ChatContentPart.FromAttachment(image), ChatContentPart.FromAttachment(document)] };

        await foreach (var _ in fixture.Service.SendMessageStreamingAsync(session, input, TestContext.Current.CancellationToken)) { }

        var contents = fixture.Client.Requests.Single().Messages.Last().Contents;
        contents.Select(content => content.GetType()).Should().Equal(typeof(TextContent), typeof(DataContent), typeof(TextContent));
        ((DataContent)contents[1]).Data.ToArray().Should().Equal(1, 2, 3);
        ((TextContent)contents[2]).Text.Should().Contain("document facts");
        var saved = await fixture.Service.CreateSnapshotAsync(session, TestContext.Current.CancellationToken);
        saved.Turns.Single().UserMessage.Parts.Select(part => part.Attachment?.Id).OfType<string>().Should().Equal("image", "doc");
        JsonSerializer.Serialize(saved).Should().NotContain("data:image");
    }

    [Fact]
    public async Task Send_WhenAttachmentMetadataIsForged_ShouldFailBeforeContactingProvider()
    {
        using var fixture = new RuntimeFixture();
        var canonical = new ChatAttachmentReference { Id = "file", FileName = "image.png", MediaType = "image/png", Size = 1, Kind = ChatAttachmentKind.Image };
        fixture.Attachments.ReadAsync(Arg.Any<ChatHistoryPartition>(), Arg.Any<string>(), "file", Arg.Any<CancellationToken>())
            .Returns(new ChatAttachmentData(canonical, [1]));
        await using var session = await fixture.Service.CreateSessionAsync("provider", ct: TestContext.Current.CancellationToken);
        session.BindPartition(new ChatHistoryPartition("owner"));
        var input = new ChatUserInput { Parts = [ChatContentPart.FromAttachment(canonical with { FileName = "forged.png" })] };
        var action = async () => { await foreach (var _ in fixture.Service.SendMessageStreamingAsync(session, input, TestContext.Current.CancellationToken)) { } };

        await action.Should().ThrowAsync<InvalidDataException>();
        fixture.Client.Requests.Should().BeEmpty();
        session.Turns.Single().Status.Should().Be(ChatExecutionStatus.Failed);
        fixture.ReleasedLeases.Should().Be(1);
    }

    [Fact]
    public void DiagnosticRedaction_WhenNestedCredentialsAppear_ShouldPreserveOrdinaryContent()
    {
        var json = JsonSerializer.SerializeToElement(new { api_key = "secret-value", nested = new { text = "Bearer abc123", max_tokens = 100 } });
        var redacted = ChatInspectionRedactor.Redact(json);
        redacted.GetProperty("api_key").GetString().Should().Be("[REDACTED]");
        redacted.GetProperty("nested").GetProperty("max_tokens").GetInt32().Should().Be(100);
        redacted.GetRawText().Should().NotContain("abc123");
    }

    private static ChatSessionSnapshot Conversation(int count)
    {
        var now = DateTimeOffset.UtcNow.AddHours(-1);
        var turns = Enumerable.Range(0, count).Select(index =>
        {
            var question = $"Question {index}: " + new string('q', 800);
            var answer = $"Answer {index}: " + new string('a', 800);
            var context = new[]
            {
                new ChatContextMessage { TurnId = $"turn-{index}", Role = AIChatRole.User, Parts = [ChatContentPart.FromText(question)] },
                new ChatContextMessage { TurnId = $"turn-{index}", Role = AIChatRole.Assistant, Parts = [ChatContentPart.FromText(answer)] }
            };
            return new ChatTurnSnapshot
            {
                Id = $"turn-{index}", Status = ChatExecutionStatus.Completed, StartedAt = now.AddMinutes(index), ContextMessages = context,
                UserMessage = new ChatMessageSnapshot { Id = $"user-{index}", Role = AIChatRole.User, Parts = context[0].Parts, CreatedAt = now.AddMinutes(index) },
                AssistantMessage = new ChatMessageSnapshot { Id = $"assistant-{index}", Role = AIChatRole.Assistant, Parts = context[1].Parts, CreatedAt = now.AddMinutes(index).AddSeconds(1) }
            };
        }).ToArray();
        return new ChatSessionSnapshot
        {
            SessionId = "restored", Title = "History", CreatedAt = now, UpdatedAt = now.AddMinutes(count),
            Settings = new ChatSessionSettings("provider", "model") { RetainedTurns = 2, AutomaticCompaction = false },
            Turns = turns, ContextMessages = turns.SelectMany(turn => turn.ContextMessages).ToArray()
        };
    }

    private sealed class RuntimeFixture : IDisposable
    {
        private readonly ServiceProvider _services = new ServiceCollection().AddSingleton(TestPermissions.AllowAll()).BuildServiceProvider();
        internal ScriptedClient Client { get; } = new();
        internal IChatAttachmentStore Attachments { get; } = Substitute.For<IChatAttachmentStore>();
        internal AIChatService Service { get; }
        internal int ReleasedLeases { get; private set; }
        internal IReadOnlyList<AIModelInfo> Models { get; set; } =
        [
            new LLMModelInfo { ModelName = "model", SupportsImage = true, SupportsDocuments = true, ContextWindow = 100000, MaxOutputTokens = 8192 },
            new LLMModelInfo { ModelName = "other", ContextWindow = 20000, MaxOutputTokens = 1024, SupportsReasoning = true,
                ReasoningLevels = [new AIReasoningLevel { Id = "deep", ProviderValue = "high" }] }
        ];

        internal RuntimeFixture(IReadOnlyList<AITool>? tools = null, Func<IChatClient, IChatClient>? decorateClient = null,
            IReadOnlyList<PublishedTool>? native = null, ModuleSkillSystemOption? policy = null,
            ChatAccessMode maximum = ChatAccessMode.FullAccess, IAIChatAgentContributor? extra = null)
        {
            var provider = Substitute.For<IAIProvider>();
            provider.Info.Returns(_ => new AIProviderInfo
            {
                ProviderId = "provider", ProviderType = "Test", DisplayName = "Test", DefaultModel = "model",
                SupportedModels = Models
            });
            provider.GetChatClient(Arg.Any<string?>()).Returns(decorateClient?.Invoke(Client) ?? Client);
            var providers = Substitute.For<IAIProviderFactory>();
            providers.GetProviderInfo("provider").Returns(_ => provider.Info);
            providers.GetDefaultProviderInfo().Returns(_ => provider.Info);
            providers.AcquireProvider(Arg.Any<string?>()).Returns(_ => new TestLease(provider, () => ReleasedLeases++));
            var capabilityStore = Substitute.For<IAgentCapabilityStateSource>();
            capabilityStore.LoadAsync(Arg.Any<CancellationToken>()).Returns(new AgentCapabilityState());
            var channels = new AgentResponseUpdateChannelContext();
            var contributors = new List<IAIChatAgentContributor>();
            if (native is not null)
            {
                var publication = new Publication(new("test", native.Select(tool => tool.Entry).ToArray()), native, []);
                contributors.Add(new AgentToolsContributor([], new AssistantTools(publication,
                    _services.GetRequiredService<IServiceScopeFactory>(), Options.Create(policy ?? new()))));
            }
            if (tools is not null) contributors.Add(new Contributor(tools));
            if (extra is not null) contributors.Add(extra);
            var factory = new AIChatAgentFactory(contributors,
                [new ToolInvocationTrackingAgentDecorator(NullLogger<ToolInvocationTrackingAgentDecorator>.Instance, channels)],
                NullLoggerFactory.Instance, _services);
            Service = new AIChatService(providers, Options.Create(new ModuleAIOption { MaximumChatAccess = maximum }), factory, capabilityStore,
                new AgentStreamingCoordinator(new AIChatRuntimeContextAccessor(), channels), Attachments);
        }

        internal ChatFacade CreateFacade(Func<bool>? allowed = null)
        {
            var caller = Substitute.For<global::Monica.Core.Identity.ICallerPrincipalResolver>();
            caller.GetPrincipalAsync(Arg.Any<CancellationToken>()).Returns(new System.Security.Claims.ClaimsPrincipal());
            return new ChatFacade(TestPermissions.Create(_ => allowed?.Invoke() ?? true), Service, Substitute.For<IAIProviderFactory>(),
                CreateResolver(), caller, new global::Monica.Core.Identity.CallerPrincipalScope());
        }

        internal ChatSessionWorkspace CreateWorkspace()
        {
            var history = Substitute.For<IChatHistoryProvider>();
            history.GetCatalogAsync(Arg.Any<ChatHistoryPartition>(), Arg.Any<CancellationToken>()).Returns(ChatHistoryCatalog.Empty);
            history.SaveSessionAsync(Arg.Any<ChatHistoryPartition>(), Arg.Any<ChatSessionSnapshot>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
                .Returns(call => new ChatHistoryWriteResult { Status = ChatHistoryWriteStatus.Succeeded, Revision = call.Arg<long>() + 1 });
            history.SetCurrentSessionAsync(Arg.Any<ChatHistoryPartition>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
                .Returns(call => new ChatHistoryWriteResult { Status = ChatHistoryWriteStatus.Succeeded, Revision = call.Arg<long>() + 1 });
            return new ChatSessionWorkspace(new ChatHistoryFacade(TestPermissions.AllowAll(), history, CreateResolver(), Service));
        }

        private static IChatHistoryPartitionResolver CreateResolver()
        {
            var resolver = Substitute.For<IChatHistoryPartitionResolver>();
            resolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(new ChatHistoryPartition("owner"));
            return resolver;
        }

        public void Dispose() { Client.Dispose(); _services.Dispose(); }
    }

    private sealed class Contributor(IReadOnlyList<AITool> tools) : IAIChatAgentContributor
    {
        public ValueTask ContributeAsync(AIChatAgentContributionContext context, CancellationToken cancellationToken = default)
        { context.AddTools(tools); return ValueTask.CompletedTask; }
    }

    private sealed class TestLease(IAIProvider provider, Action release) : IAIProviderLease
    {
        public IAIProvider Provider => provider;
        public long ConfigurationRevision => 7;
        public string RedactDiagnostic(string message) => message.Replace("test-api-key", "[REDACTED]", StringComparison.Ordinal);
        public void Dispose() => release();
    }

    private sealed class ScriptedClient : IChatClient
    {
        private int _streamCalls;
        internal List<(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options)> Requests { get; } = [];
        internal Func<int, IReadOnlyList<ChatMessage>, ChatOptions?, IReadOnlyList<AIContent>> Stream { get; set; } = (_, _, _) => [new TextContent("answer")];
        internal Exception? SummaryError { get; set; }
        internal Exception? StreamStartError { get; set; }
        internal bool WaitAfterFirstContent { get; set; }
        internal int DisposeCount { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests.Add((messages.ToArray(), options));
            if (SummaryError is not null) throw SummaryError;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Earlier goals and decisions.")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => StreamStartError is null ? ReadAsync(messages, options, cancellationToken) : throw StreamStartError;

        private async IAsyncEnumerable<ChatResponseUpdate> ReadAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var input = messages.ToArray();
            Requests.Add((input, options));
            var index = _streamCalls++;
            foreach (var content in Stream(index, input, options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
                if (WaitAfterFirstContent) await new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task.WaitAsync(cancellationToken);
                await Task.Yield();
            }
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails
            {
                InputTokenCount = 10 + index, OutputTokenCount = 5
            })]);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(IChatClient) ? this : null;
        public void Dispose() => DisposeCount++;
    }
}
