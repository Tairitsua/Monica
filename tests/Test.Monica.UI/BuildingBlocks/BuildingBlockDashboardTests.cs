using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.BuildingBlocks.Models;
using Monica.Core.Results;
using Monica.BuildingBlocks.UI.UIBuildingBlocks.Components;
using Xunit;

namespace Test.Monica.UI.BuildingBlocks;

public sealed class BuildingBlockDashboardTests
{
    internal static readonly TimeSpan ObservationTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Overview_keeps_the_complete_host_and_block_identities()
    {
        const string version = "1.0.0-rc.12+01be8bf141939bf820187df9f2fd2775313434e7";
        const string fullKey = "Ordering.Application.Commands.Handlers.ApproveOrderWithAnUninterruptedTechnicalIdentity";
        var summary = CreateSummary(fullKey, "Approve Order");
        await using var context = new BuildingBlocksUiTestContext(new StubBuildingBlocksUiDataSource(Result.Success(Snapshot([summary], version))));
        var cut = RenderWorkbench(context, "/building-blocks");
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("ordering-api").And.Contain(version).And.Contain(fullKey).And.Contain(summary.Title), ObservationTimeout);
    }

    [Fact]
    public async Task Empty_dashboard_does_not_present_full_context_coverage()
    {
        await using var context = new BuildingBlocksUiTestContext(new StubBuildingBlocksUiDataSource(Result.Success(Snapshot([]))));
        var cut = RenderWorkbench(context, "/building-blocks");
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Workbench:emptyTitle").And.Contain("Workbench:emptyBody").And.NotContain("Workbench:ov:coverageHeading"), ObservationTimeout);
    }

    [Fact]
    public async Task Failed_dashboard_offers_refresh_and_retry_without_inventory()
    {
        await using var context = new BuildingBlocksUiTestContext(new StubBuildingBlocksUiDataSource(Result.Failure<BuildingBlockDashboardSnapshot>("catalog unavailable")));
        var cut = RenderWorkbench(context, "/building-blocks");
        await cut.WaitForAssertionAsync(() => cut.Markup.Should().Contain("Workbench:loadFailedTitle").And.Contain("Workbench:retry").And.NotContain("Workbench:ov:coverageHeading"), ObservationTimeout);
    }

    [Fact]
    public async Task Full_identity_dossier_keeps_unresolved_requirements_and_opens_resolved_links_safely()
    {
        var summary = CreateSummary("Ordering.Application.CommandApproveOrder", "Approve Order");
        var detail = new BuildingBlockDetail
        {
            Summary = summary,
            Requirements =
            [
                new() { Id = "ORD-REQ-001", Title = "Order approval requirement", Href = "https://example.com/requirements/ORD-REQ-001" },
                new() { Id = "ORD-REQ-002", Title = "ORD-REQ-002" }
            ]
        };
        await using var context = new BuildingBlocksUiTestContext(new StubBuildingBlocksUiDataSource(Result.Success(Snapshot([summary])), Result.Success(detail)));
        _ = RenderWorkbench(context, "/building-blocks?inspect=" + Uri.EscapeDataString(summary.Key));

        var link = await context.DialogProvider.WaitForElementAsync(
            "a[href='https://example.com/requirements/ORD-REQ-001']", ObservationTimeout);
        link.GetAttribute("target").Should().Be("_blank");
        link.GetAttribute("rel").Should().Be("noopener noreferrer");
        context.DialogProvider.Markup.Should().Contain("ORD-REQ-002").And.Contain("Workbench:sheet:reqUnresolved");
    }

    internal static IRenderedComponent<BuildingBlocksWorkspace> RenderWorkbench(BuildingBlocksUiTestContext context, string path)
    {
        context.Services.GetRequiredService<NavigationManager>().NavigateTo(path);
        return context.Render<BuildingBlocksWorkspace>(parameters => parameters
            .Add(component => component.ActiveRoute, path.Split('?')[0]));
    }

    internal static BuildingBlockDashboardSnapshot Snapshot(IReadOnlyList<BuildingBlockSummary> blocks, string version = "2.3.0") => new()
    {
        Service = new() { ProjectName = "Ordering.Api", AppId = "ordering-api", AppName = "Ordering Service", AppVersion = version },
        TotalBuildingBlocks = blocks.Count,
        Blocks = blocks,
        CapturedAt = DateTimeOffset.UtcNow,
        DistinctKinds = blocks.Select(block => block.Kind).Distinct().Count(),
        Kinds = blocks.GroupBy(block => block.Kind).Select(group => new BuildingBlockKindStatistics { Kind = group.Key, Count = group.Count() }).ToArray(),
        Dependencies = new() { IsolatedBuildingBlockCount = blocks.Count },
        Alerts = new(),
        Coverage = Enum.GetValues<BuildingBlockCoverageKind>().Select(kind => new BuildingBlockCoverageMetric { Kind = kind, Total = blocks.Count }).ToArray(),
        CoverageGaps = blocks.Select(block => new BuildingBlockCoverageGap { BuildingBlock = block, MissingCoverage = [BuildingBlockCoverageKind.Ownership] }).ToArray()
    };

    internal static BuildingBlockSummary CreateSummary(string key, string title, BuildingBlockKind kind = BuildingBlockKind.ApplicationRequestHandler) => new()
    {
        Key = key, Title = title, Kind = kind, Description = "Approves an eligible order.",
        HasExplicitMetadata = true, RequirementCount = 2, MethodCount = 1
    };
}
