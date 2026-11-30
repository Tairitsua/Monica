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
}
