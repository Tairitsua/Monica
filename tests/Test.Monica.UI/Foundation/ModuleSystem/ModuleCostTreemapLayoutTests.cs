using AwesomeAssertions;
using Monica.Core.UI.ModuleSystem.Support;
using Xunit;

namespace Test.Monica.UI.ModuleSystem;

public sealed class ModuleCostTreemapLayoutTests
{
    [Theory]
    [InlineData(800, 300)]
    [InlineData(340, 600)]
    public void Partition_WhenSplittingEitherAxis_ShouldPreserveAreaAndKeepTilesDisjoint(int width, int height)
    {
        var modules = ModuleSystemWorkbenchTestData.Snapshot().Modules;
        var tiles = ModuleCostTreemapLayout.Partition(modules, ModuleCostMetric.Total, width, height);

        tiles.Should().HaveCount(2);
        tiles[0].Module.Should().BeSameAs(modules[1]);
        tiles[0].Value.Should().Be(14);
        tiles[0].Width.Should().BeApproximately(width >= height ? width * .7 : width, 1e-8);
        tiles.Sum(tile => tile.Width * tile.Height).Should().BeApproximately(width * height, 1e-8);
        foreach (var tile in tiles)
            (tile.Width * tile.Height).Should().BeApproximately(width * height * tile.Value / 20, 1e-8);
        (tiles[0].X + tiles[0].Width <= tiles[1].X || tiles[0].Y + tiles[0].Height <= tiles[1].Y).Should().BeTrue();
    }

    [Fact]
    public void Partition_WhenChangingMetric_ShouldReorderAndExcludeUntimedOrDisabledModules()
    {
        var modules = ModuleSystemWorkbenchTestData.Snapshot().Modules;
        var serial = ModuleCostTreemapLayout.Partition(modules, ModuleCostMetric.Serial, 600, 300);
        serial.Select(tile => tile.Value).Should().Equal(6d, 2d);
        serial[0].Module.Should().BeSameAs(modules[0]);
        var parallel = ModuleCostTreemapLayout.Partition(modules, ModuleCostMetric.Parallel, 600, 300);
        parallel.Should().ContainSingle().Which.Value.Should().Be(12);
        parallel[0].Width.Should().Be(600);
        ModuleCostTreemapLayout.Partition([modules[0], modules[1] with { IsActive = false }],
            ModuleCostMetric.Parallel, 600, 300).Should().BeEmpty();
        ModuleCostTreemapLayout.Partition(modules, ModuleCostMetric.Total, 0, 300).Should().BeEmpty();
    }
}
