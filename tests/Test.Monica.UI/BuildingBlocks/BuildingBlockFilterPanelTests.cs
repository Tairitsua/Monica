using AwesomeAssertions;
using Bunit;
using Monica.BuildingBlocks.Models;
using Monica.Core.Results;
using Xunit;
using static Test.Monica.UI.BuildingBlocks.BuildingBlockDashboardTests;

namespace Test.Monica.UI.BuildingBlocks;

public sealed class BuildingBlockFilterPanelTests
{
    [Fact]
    public async Task Explicitly_cleared_kinds_stay_empty_until_the_operator_selects_all()
    {
        BuildingBlockSummary[] blocks =
        [
            CreateSummary("Ordering.Api.Request", "First service"),
            CreateSummary("Ordering.Api.OtherRequest", "Second service"),
            CreateSummary("Ordering.Api.Order", "Order aggregate", BuildingBlockKind.Entity)
        ];
        await using var context = new BuildingBlocksUiTestContext(new StubBuildingBlocksUiDataSource(Result.Success(Snapshot(blocks))));
        var cut = RenderWorkbench(context, "/building-blocks/catalog?kinds=none");
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Workbench:controls:noKindsTitle").And.NotContain("Order aggregate"), ObservationTimeout);

        await cut.InvokeAsync(() => cut.FindAll("button")
            .Last(button => button.TextContent.Contains("Workbench:controls:selectAll", StringComparison.Ordinal)).ClickAsync());
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("First service").And.Contain("Second service").And.Contain("Order aggregate"), ObservationTimeout);
    }

    [Fact]
    public async Task Large_graph_defaults_to_compact_cards_and_focus_edges_with_operator_overrides()
    {
        var blocks = Enumerable.Range(0, 125).Select(index =>
        {
            var nextKey = $"Ordering.Api.Block{(index + 1) % 125}";
            var next2Key = $"Ordering.Api.Block{(index + 2) % 125}";
            return new BuildingBlockSummary
            {
                Key = $"Ordering.Api.Block{index}",
                Title = $"Block {index}",
                Kind = BuildingBlockKind.DomainService,
                Description = "Large topology test block.",
                HasExplicitMetadata = true,
                Dependencies =
                [
                    new() { Key = nextKey, Title = nextKey },
                    new() { Key = next2Key, Title = next2Key }
                ]
            };
        }).ToArray();

        await using var context = new BuildingBlocksUiTestContext(new StubBuildingBlocksUiDataSource(Result.Success(Snapshot(blocks))));
        var cut = RenderWorkbench(context, "/building-blocks/graph?mode=layered");

        string[] toggles = ["Workbench:graph:compactCards", "Workbench:graph:focusEdgesOnly"];
        AngleSharp.Dom.IElement Button(string key) => cut.FindAll("button")
            .First(button => button.TextContent.Contains(key, StringComparison.Ordinal));

        await cut.WaitForAssertionAsync(() =>
        {
            foreach (var key in toggles)
                Button(key).GetAttribute("aria-pressed").Should().Be("true");
        }, ObservationTimeout);

        foreach (var key in toggles)
        {
            await cut.InvokeAsync(() => Button(key).ClickAsync());
            await cut.WaitForAssertionAsync(() => Button(key).GetAttribute("aria-pressed").Should().Be("false"), ObservationTimeout);
        }
    }
}
