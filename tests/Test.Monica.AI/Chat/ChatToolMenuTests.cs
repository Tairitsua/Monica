using Microsoft.Extensions.AI;
using Monica.AI.Services.Support;
using Xunit;

namespace Test.Monica.AI.Chat;

public sealed class ChatToolMenuTests
{
    [Fact]
    public void Search_ActivatesTypedSchemasOnlyInTheRequestingTurn()
    {
        var tools = Enumerable.Range(0, 180).Select(index =>
            (AITool)AIFunctionFactory.Create((int value) => value, $"orders_{index:D3}")).ToList();
        tools.Add(AIFunctionFactory.Create(() => true, "jobs_status"));
        var menu = new ChatToolMenu();
        Assert.True(menu.Initialize(tools, "jobs"));
        var search = AIFunctionFactory.Create(menu.SearchTools, "search_tools");
        var options = new ChatOptions { Tools = [.. tools, search] };
        var first = options.Clone();
        menu.SelectSchemas(first);
        Assert.Equal(["jobs_status", "search_tools"], first.Tools!.Select(tool => tool.Name));

        menu.SearchTools("orders", 2);
        var second = options.Clone();
        menu.SelectSchemas(second);
        Assert.Equal(14, second.Tools!.Count);
        Assert.Contains(tools[24], second.Tools);
        Assert.DoesNotContain(tools[23], second.Tools);
        Assert.Equal(182, options.Tools.Count);

        var next = new ChatToolMenu();
        Assert.True(next.Initialize(tools, null));
        next.SelectSchemas(options);
        Assert.Same(search, Assert.Single(options.Tools));
    }

    [Fact]
    public void SmallCatalog_PreservesEveryFunction()
    {
        var menu = new ChatToolMenu();
        var tool = AIFunctionFactory.Create(() => true, "status");
        var request = new ChatOptions { Tools = [tool] };
        Assert.False(menu.Initialize([tool], null));
        menu.SelectSchemas(request);
        Assert.Same(tool, Assert.Single(request.Tools));
    }
}
