using Monica.Core.Execution;
using Monica.Core.TypeDiscovery.Models;
using Monica.Modules;
using Monica.BuildingBlocks.Services.Support;

namespace Monica.BuildingBlocks.Models;

/// <summary>A group of executable application methods.</summary>
public sealed class OperationBuildingBlock : BuildingBlock
{
    private OperationBuildingBlock(BusinessTypeShape shape, BuildingBlockCatalog catalog)
        : base(shape, BuildingBlockKind.Operation, catalog, ApplicationExecutionPoints.Operation) { }

    protected override bool ShouldAnalyzeConstructorDependencies => true;
    protected override BuildingBlockNamingRule DefaultConventionOption() => new() { Prefix = "Operation" };

    internal static BuildingBlock Create(BusinessTypeShape shape, BuildingBlockCatalog catalog)
    {
        var unit = new OperationBuildingBlock(shape, catalog);
        unit.CheckMode();
        unit.InitializeMethods();
        return unit;
    }
}
