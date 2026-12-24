using Monica.DataChannel.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.BuildingBlocks.Services.Support;

namespace Monica.BuildingBlocks.Models;

/// <summary>
/// Describes a channel declaration without constructing the setup or activating any pipelines.
/// </summary>
public sealed class DataChannelSetupBuildingBlock : BuildingBlock
{
    private DataChannelSetupBuildingBlock(BusinessTypeShape shape, BuildingBlockCatalog catalog)
        : base(shape, BuildingBlockKind.DataChannelSetup, catalog)
    {
    }

    protected override bool ShouldAnalyzeConstructorDependencies => true;

    internal static BuildingBlock Create(BusinessTypeShape shape, BuildingBlockCatalog catalog)
    {
        var unit = new DataChannelSetupBuildingBlock(shape, catalog);
        unit.CheckMode();
        unit.InitializeMethods<IDataChannelSetup>();
        return unit;
    }
}
