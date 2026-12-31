using Monica.AI.Assistant.UI.Conversation;
using Xunit;
using AwesomeAssertions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.Assistant.UI.Localization;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Chat.Components;
using Monica.AI.UI.Chat.Support;
using Monica.Testing.Localization;

namespace Test.Monica.AI.UI.Chat.Components;

public sealed class ChatWorkbenchPresentationTests : BunitContext
{
    public ChatWorkbenchPresentationTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Monica.UI.Primitives/popover.js");
        Services.AddSingleton<IStringLocalizer<global::Monica.UI.Localization.SharedResource>, EchoStringLocalizer<global::Monica.UI.Localization.SharedResource>>();
        Services.AddOptions<global::Monica.Modules.ModuleUIConsoleOption>();
        Services.AddOptions<global::Monica.Modules.ModuleClockOption>();
        Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        Services.AddSingleton<IStringLocalizer<AssistantResource>, EchoStringLocalizer<AssistantResource>>();
        Services.AddSingleton<IStringLocalizer<AIResource>, EchoStringLocalizer<AIResource>>();
        SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", true));
    }

    [Fact]
    public void Context_WhenCapacityIsUnspecified_ShouldUseThePlanningDefault()
    {
        var view = Render<ChatContextIndicator>(parameters => parameters
            .Add(component => component.Usage, new ChatContextUsage { EstimatedNextInputTokens = 800 }));

        var usage = new ChatContextUsage { EstimatedNextInputTokens = 800 };
        var expectedPercent = (usage.OccupancyRatio ?? 0) * 100;
        double.Parse(view.Find("progress").GetAttribute("value")!,
            System.Globalization.CultureInfo.InvariantCulture).Should().BeApproximately(expectedPercent, 0.000001);
        expectedPercent.Should().BeLessThan(1);
    }

    [Fact]
    public void ContextActivator_ShouldIdentifyItsDetailsWithOneAccessibleControl()
    {
        var view = Render<ChatContextIndicator>();
        var trigger = view.Find("button[aria-controls]");
        trigger.GetAttribute("aria-label").Should().NotBeNullOrEmpty();
        trigger.GetAttribute("aria-controls").Should().Be(view.Find("[role='dialog']").Id);
        view.FindAll("[role='button'] [role='button'], button button").Should().BeEmpty();
    }

    [Fact]
    public void Process_ShouldPreserveRequestToolOrderAndCollapseAfterCompletion()
    {
        ChatExecutionStep[] steps =
        [
            Request("request-1", 1, "first-model"),
            new() { Id = "tool", Sequence = 2, Kind = ChatExecutionStepKind.Tool, Status = ChatExecutionStatus.Completed,
                Tool = new ChatToolExecution { CallId = "call", Name = "retrieve-knowledge" } },
            Request("request-2", 3, "last-model")
        ];
        var view = Render<ChatExecutionProcess>(parameters => parameters
            .Add(component => component.Steps, steps).Add(component => component.Running, true));

        var headings = view.FindAll(".step-heading").Select(element => element.TextContent).ToArray();
        headings[0].Should().Contain("first-model");
        headings[1].Should().Contain("retrieve-knowledge");
        headings[2].Should().Contain("last-model");

        view.Render(parameters => parameters.Add(component => component.Steps, steps).Add(component => component.Running, false));
        view.FindAll(".process-step").Should().BeEmpty();
    }

    [Fact]
    public void TimelineWindow_ShouldKeepFocusedIntervalsInsideRecordedExtent()
    {
        var viewport = new TrajectoryViewport();
        viewport.UpdateExtent(100);
        viewport.Focus(20, 40);
        viewport.Zoom(.5);
        viewport.Start.Should().Be(25);
        viewport.End.Should().Be(35);
        viewport.Pan(-10);
        viewport.Start.Should().Be(0);
        viewport.End.Should().Be(10);
        viewport.Pan(20);
        viewport.End.Should().Be(100);
        viewport.Start.Should().Be(90);
        viewport.Reset();
        viewport.Width.Should().Be(100);
    }

    private static ChatExecutionStep Request(string id, long sequence, string model) => new()
    {
        Id = id, Sequence = sequence, Kind = ChatExecutionStepKind.ModelRequest, Status = ChatExecutionStatus.Completed,
        Request = new ChatModelRequest
        {
            ProviderId = "provider", ModelName = model, Settings = new ChatSessionSettings("provider", model, null, null),
            Output = [new ChatContentPart { Kind = ChatContentKind.Reasoning, Text = "reasoning evidence" }]
        }
    };
}
