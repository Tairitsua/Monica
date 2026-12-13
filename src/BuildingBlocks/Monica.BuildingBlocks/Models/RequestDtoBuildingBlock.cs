using Monica.Core.TypeDiscovery.Models;
using Monica.Core.Mediator;
using Monica.Modules;
using Monica.BuildingBlocks.Services.Support;

namespace Monica.BuildingBlocks.Models;

/// <summary>
/// Request class
/// </summary>
public class RequestDtoBuildingBlock : BuildingBlock
{
    internal RequestDtoBuildingBlock(BusinessTypeShape shape, BuildingBlockCatalog catalog)
        : base(shape, BuildingBlockKind.RequestDto, catalog)
    {
    }

    protected override BuildingBlockNamingRule DefaultConventionOption() => RequestNamingRule(ClrType, "Command", "Query");

    internal static BuildingBlockNamingRule RequestNamingRule(Type request, string commandPrefix, string queryPrefix) =>
        UsesCommandPrefix(request) switch
        {
            true => BuildingBlockNamingRule.ForPurpose(commandPrefix),
            false => BuildingBlockNamingRule.ForPurpose(queryPrefix),
            null => BuildingBlockNamingRule.ForPurpose(commandPrefix, queryPrefix)
        };

    internal static bool? UsesCommandPrefix(Type request)
    {
        if (typeof(ICommandRequest).IsAssignableFrom(request)) return true;
        if (typeof(IQueryRequest).IsAssignableFrom(request)) return false;

        // For unmarked mediator requests the catalog uses the request name as a naming hint.
        if (request.Name.StartsWith("Command", StringComparison.Ordinal)) return true;
        if (request.Name.StartsWith("Query", StringComparison.Ordinal)) return false;
        return null;
    }

    internal static BuildingBlock Create(BusinessTypeShape shape, BuildingBlockCatalog catalog)
    {
        var unit = new RequestDtoBuildingBlock(shape, catalog);
        unit.CheckMode();
        return unit;
    }
}
