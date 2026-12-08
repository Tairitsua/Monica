using AwesomeAssertions;
using Bunit;
using Monica.BuildingBlocks.Models;
using Monica.Core.Results;
using Xunit;
using static Test.Monica.Framework.UI.BuildingBlocks.BuildingBlockDashboardTests;

namespace Test.Monica.Framework.UI.BuildingBlocks;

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
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Workbench:controls:noKindsTitle").And.NotContain("Order aggregate"));

        cut.FindAll("button").Last(button => button.TextContent.Contains("Workbench:controls:selectAll", StringComparison.Ordinal)).Click();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("First service").And.Contain("Second service").And.Contain("Order aggregate"));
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

        cut.WaitForAssertion(() =>
        {
            var compactButton = cut.FindAll("button").First(button => button.TextContent.Contains("Workbench:graph:compactCards", StringComparison.Ordinal));
            var focusEdgesButton = cut.FindAll("button").First(button => button.TextContent.Contains("Workbench:graph:focusEdgesOnly", StringComparison.Ordinal));
            compactButton.GetAttribute("aria-pressed").Should().Be("true");
            focusEdgesButton.GetAttribute("aria-pressed").Should().Be("true");
        });

        cut.FindAll("button").First(button => button.TextContent.Contains("Workbench:graph:compactCards", StringComparison.Ordinal)).Click();
        cut.WaitForAssertion(() =>
            cut.FindAll("button").First(button => button.TextContent.Contains("Workbench:graph:compactCards", StringComparison.Ordinal))
                .GetAttribute("aria-pressed").Should().Be("false"));

        cut.FindAll("button").First(button => button.TextContent.Contains("Workbench:graph:focusEdgesOnly", StringComparison.Ordinal)).Click();
        cut.WaitForAssertion(() =>
            cut.FindAll("button").First(button => button.TextContent.Contains("Workbench:graph:focusEdgesOnly", StringComparison.Ordinal))
                .GetAttribute("aria-pressed").Should().Be("false"));
    }
}
