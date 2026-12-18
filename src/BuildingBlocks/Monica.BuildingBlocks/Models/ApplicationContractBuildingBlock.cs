using Monica.ApplicationModel.Annotations;
using Monica.Core.TypeDiscovery.Models;
using Monica.Modules;
using Monica.BuildingBlocks.Services.Support;

namespace Monica.BuildingBlocks.Models;

/// <summary>A typed application contract used by callers.</summary>
public sealed class ApplicationContractBuildingBlock : BuildingBlock
{
    private ApplicationContractBuildingBlock(BusinessTypeShape shape, BuildingBlockCatalog catalog)
        : base(shape, BuildingBlockKind.ApplicationContract, catalog) { }

    protected override BuildingBlockNamingRule DefaultConventionOption() => new()
    {
        Prefix = "I",
        Suffix = $"{Shape.GetAttribute<ApplicationContractAttribute>()!.Intent}Api"
    };

    internal static BuildingBlock Create(BusinessTypeShape shape, BuildingBlockCatalog catalog)
    {
        var unit = new ApplicationContractBuildingBlock(shape, catalog);
        unit.CheckMode();
        unit.Methods = catalog.Documentation.GetApplicationMethods(shape.Type);
        return unit;
    }
}
