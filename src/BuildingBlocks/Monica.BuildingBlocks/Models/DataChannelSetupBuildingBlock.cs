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

    // Match the optional Labs contract on the discovered type without loading DataChannel into every host.
    internal static bool Matches(BusinessTypeShape shape) =>
        shape.Interfaces.Any(static contract =>
            contract.FullName == "Monica.DataChannel.Abstractions.IDataChannelSetup" &&
            contract.Assembly.GetName().Name == "Monica.DataChannel");

    internal static BuildingBlock Create(BusinessTypeShape shape, BuildingBlockCatalog catalog)
    {
        var unit = new DataChannelSetupBuildingBlock(shape, catalog);
        unit.CheckMode();
        unit.InitializeMethods();
        return unit;
    }
}
