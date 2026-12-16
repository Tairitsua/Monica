using System.Text.Json;
using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.BuildingBlocks.UI.UIBuildingBlocks.Components;
using Monica.Core.Results;
using Xunit;
using static Test.Monica.UI.BuildingBlocks.BuildingBlockDashboardTests;

namespace Test.Monica.UI.BuildingBlocks;

public sealed class BuildingBlockGraphCanvasTests
{
    [Fact]
    public async Task Selection_WhenSeveralNodesArePicked_ShouldSendOnlyViewChanges()
    {
        var blocks = new[]
        {
            CreateSummary("Ordering.PlaceOrder", "Place order"),
            CreateSummary("Ordering.ApproveOrder", "Approve order"),
            CreateSummary("Ordering.CancelOrder", "Cancel order")
        };
        await using var context = new BuildingBlocksUiTestContext(
            new StubBuildingBlocksUiDataSource(Result.Success(Snapshot(blocks))));
        var module = context.JSInterop.SetupModule("MoHost.module",
            ["./_content/Monica.BuildingBlocks.UI/UIBuildingBlocks/buildingBlockGraph.js"]);
        module.Mode = JSRuntimeMode.Loose;
        var cut = RenderWorkbench(context, "/building-blocks/graph");
        await cut.WaitForAssertionAsync(() =>
        {
            module.Invocations["setData"].Should().ContainSingle();
            module.Invocations["setView"].Should().ContainSingle();
            var data = JsonSerializer.SerializeToElement(module.Invocations["setData"][0].Arguments[1], JsonSerializerOptions.Web);
            data.GetProperty("icons").TryGetProperty("ApplicationRequestHandler", out _).Should().BeTrue();
            foreach (var node in data.GetProperty("nodes").EnumerateArray())
                node.TryGetProperty("icon", out _).Should().BeFalse();
        }, ObservationTimeout);

        foreach (var (block, index) in blocks.Select((block, index) => (block, index)))
        {
            var canvas = cut.FindComponent<BuildingBlockGraphCanvas>();
            await canvas.InvokeAsync(() => canvas.Instance.OnGraphCommand("pick", block.Key, 0, 0));
            await cut.WaitForAssertionAsync(() =>
            {
                module.Invocations["setData"].Should().ContainSingle();
                module.Invocations["setView"].Should().HaveCount(index + 2);
                var view = JsonSerializer.SerializeToElement(module.Invocations["setView"][^1].Arguments[1], JsonSerializerOptions.Web);
                view.GetProperty("selectedKey").GetString().Should().Be(block.Key);
                view.TryGetProperty("nodes", out _).Should().BeFalse();
            }, ObservationTimeout);
        }
    }

    [Fact]
    public async Task Scope_WhenViewChangesAndThenFiltersChange_ShouldTransferOnlyNewPopulation()
    {
        var blocks = new[]
        {
            CreateSummary("Ordering.PlaceOrder", "Place order"),
            CreateSummary("Ordering.ApproveOrder", "Approve order")
        };
        await using var context = new BuildingBlocksUiTestContext(
            new StubBuildingBlocksUiDataSource(Result.Success(Snapshot(blocks))));
        var module = context.JSInterop.SetupModule("MoHost.module",
            ["./_content/Monica.BuildingBlocks.UI/UIBuildingBlocks/buildingBlockGraph.js"]);
        module.Mode = JSRuntimeMode.Loose;
        var cut = RenderWorkbench(context, "/building-blocks/graph");
        await cut.WaitForAssertionAsync(() => module.Invocations["setView"].Should().ContainSingle(), ObservationTimeout);
        var navigation = context.Services.GetRequiredService<NavigationManager>();

        await cut.InvokeAsync(() => navigation.NavigateTo("/building-blocks/graph?mode=groups&group=owner&density=compact&edges=focus&cross=1"));
        await cut.WaitForAssertionAsync(() =>
        {
            module.Invocations["setData"].Should().ContainSingle();
            module.Invocations["setView"].Should().HaveCount(2);
        }, ObservationTimeout);

        await cut.InvokeAsync(() => navigation.NavigateTo("/building-blocks/graph?mode=groups&group=owner&density=compact&edges=focus&cross=1&q=Ordering.ApproveOrder"));
        await cut.WaitForAssertionAsync(() =>
        {
            module.Invocations["setData"].Should().HaveCount(2);
            var initial = JsonSerializer.SerializeToElement(module.Invocations["setData"][0].Arguments[1], JsonSerializerOptions.Web);
            var filtered = JsonSerializer.SerializeToElement(module.Invocations["setData"][1].Arguments[1], JsonSerializerOptions.Web);
            filtered.GetProperty("dataVersion").GetInt64().Should().NotBe(initial.GetProperty("dataVersion").GetInt64());
            filtered.GetProperty("nodes").GetArrayLength().Should().Be(1);
        }, ObservationTimeout);
    }
}
