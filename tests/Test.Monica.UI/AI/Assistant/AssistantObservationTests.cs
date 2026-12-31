using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Monica.AI.Assistant.UI;
using Monica.AI.Assistant.UI.Conversation;
using Monica.AI.Chat.Models;
using Monica.UI.Routing;
using Xunit;

namespace Test.Monica.UI.AI.Assistant;

public sealed class AssistantObservationTests
{
    [Fact]
    public void ReplicaCitation_MatchesBothIdentitiesOnOneRowAndKeepsTheOriginalStep()
    {
        var run = Guid.NewGuid();
        var requested = JsonSerializer.SerializeToElement(new { appId = "billing", runId = run.ToString("N") });
        var source = Step("discovery_read", new { runs = new[] { new { appId = "billing", runId = run } } });
        var unrelated = Step("discovery_read", new
        {
            runs = new[] { new { appId = "orders", runId = run }, new { appId = "billing", runId = Guid.NewGuid() } }
        }) with { Sequence = 4 };
        Assert.Same(source, AssistantObservation.Find([source, unrelated], "discovery.replicas", requested, [], null));
        Assert.Null(AssistantObservation.Find([source, unrelated], "discovery.replicas", requested, [], 4));
        Assert.Null(AssistantObservation.Find([source with { Status = ChatExecutionStatus.Failed }],
            "discovery.replicas", requested, [], null));
    }

    [Fact]
    public void JobCitation_RequiresAnActualSuccessfulResultFromTheRightFunction()
    {
        var requested = JsonSerializer.SerializeToElement(new { instanceId = "exec-01" });
        var source = Step("jobs_query_executions", new { items = new[] { new { instanceId = "exec-01" } } });
        Assert.Same(source, AssistantObservation.Find([source], "jobs.executions", requested, [], 1));
        var created = Step("jobs_run_recurring_now", new { instanceId = "exec-01" });
        Assert.Same(created, AssistantObservation.Find([created], "jobs.executions", requested, [], null));
        Assert.Null(AssistantObservation.Find([created], "jobs.executions",
            JsonSerializer.SerializeToElement(new { instanceId = "exec-02" }), [], null));
        var wrong = Step("untrusted", new { instanceId = "exec-01" });
        var broken = source with { Tool = source.Tool! with { Result = "partial response" } };
        Assert.Null(AssistantObservation.Find([wrong, broken], "jobs.executions", requested, [], null));
    }

    [Fact]
    public void StateCitation_MustMatchThePathInsideTheRequestedDefinition()
    {
        var state = Step("configuration_get_definition_state", new
        {
            definition = new { definitionKey = "retry" },
            effectiveValues = new[] { new { logicalPath = "Count", configurationPath = "Retry:Count" } }
        });
        var args = JsonSerializer.SerializeToElement(new { definitionKey = "retry", path = "Retry:Count" });
        Assert.Same(state, AssistantObservation.Find([state], "configuration.state", args, [], null));
        var missing = JsonSerializer.SerializeToElement(new { definitionKey = "retry", path = "Timeout" });
        Assert.Null(AssistantObservation.Find([state], "configuration.state", missing, [], null));
    }

    [Fact]
    public void ResourceCitation_DoesNotFollowAReplacement()
    {
        var source = Step("runtime_capture_resources", new[] { new { instanceId = "sync", registrationId = "old" } });
        var args = JsonSerializer.SerializeToElement(new { instanceId = "sync", registrationId = "new" });
        Assert.Null(AssistantObservation.Find([source], "runtime.instances", args, [], null));
        var history = Step("configuration_get_group_history", new[] { new { mutationGroupId = "change" } });
        Assert.Same(history, AssistantObservation.Find([history], "configuration.history",
            JsonSerializer.SerializeToElement(new { groupId = "change" }), [], null));
    }

    [Fact]
    public void TypedTarget_EncodesOpaqueValuesAndDisallowsUndeclaredParameters()
    {
        var view = UIDestination.Create<ComponentBase, Filter>("orders", "Orders",
            args => UIDestination.Query("/orders", ("id", args.Id)), args => args.Id);
        var selected = UIPageContext.For("orders", "Order", new { id = "a&x=b /?#" });
        Assert.Equal("orders?id=a%26x%3Db%20%2F%3F%23", view.Build(selected.Parameters));
        Assert.Throws<JsonException>(() => view.Build(JsonSerializer.SerializeToElement(new { url = "/elsewhere" })));
    }

    [Theory]
    [InlineData("//example.test/orders")]
    [InlineData("https://example.test")]
    [InlineData("../outside")]
    [InlineData("%2E%2E/orders")]
    public void TypedTarget_RejectsNonLocalPaths(string route)
    {
        var view = UIDestination.Create<ComponentBase, Filter>("orders", "Orders", _ => route);
        Assert.Throws<InvalidOperationException>(() => view.Build(JsonSerializer.SerializeToElement(new { })));
    }

    [Theory]
    [InlineData("jobs.executions?instanceId=1", false)]
    [InlineData("/jobs/executions?instanceId=1", false)]
    [InlineData("https://demo.example/jobs/executions", false)]
    [InlineData("https://DEMO.EXAMPLE:443/app", false)]
    [InlineData("#mo-ai-capability-skill-Skill%3Aread", false)]
    [InlineData("//demo.example/elsewhere", false)]
    [InlineData("https://docs.example/guide", true)]
    [InlineData("http://docs.example/guide", true)]
    public void ModelMarkdown_OnlyExternalWebUrlsAreOrdinaryLinks(string target, bool expected)
    {
        Assert.Equal(expected, ChatMarkdownCapabilityLinks.IsExternal(target, new Uri("https://demo.example/app/")));
    }

    private sealed record Filter(string? Id = null);

    private static ChatExecutionStep Step(string name, object data) => new()
    {
        Id = Guid.NewGuid().ToString("N"), Sequence = 1, Status = ChatExecutionStatus.Completed,
        Kind = ChatExecutionStepKind.Tool,
        Tool = new ChatToolExecution { CallId = "call", Name = name, Result = JsonSerializer.Serialize(new { data }) }
    };
}
