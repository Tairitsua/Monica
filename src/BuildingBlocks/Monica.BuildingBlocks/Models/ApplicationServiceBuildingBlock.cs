using Monica.Core.Execution;
using Monica.Core.TypeDiscovery.Models;
using Monica.Modules;
using Monica.BuildingBlocks.Services.Support;

namespace Monica.BuildingBlocks.Models;

/// <summary>One concrete application service and the operations declared by that type.</summary>
public abstract class ApplicationServiceBuildingBlock : BuildingBlock
{
    private protected ApplicationServiceBuildingBlock(BusinessTypeShape shape, BuildingBlockKind kind,
        BuildingBlockCatalog catalog, Type? contractType = null)
        : base(shape, kind, catalog, ApplicationExecutionPoints.Operation)
    {
        ContractType = contractType;
        CheckMode();
        Methods = catalog.Documentation.GetApplicationMethods(shape.Type);
    }

    /// <summary>The API served by this handler, or null for an HTTP-only service.</summary>
    public Type? ContractType { get; }

    protected sealed override bool ShouldAnalyzeConstructorDependencies => true;
    protected sealed override BuildingBlockNamingRule DefaultConventionOption() =>
        BuildingBlockNamingRule.ForPurpose(Kind == BuildingBlockKind.ResourceService ? "Resource" : Kind.ToString());

    /// <inheritdoc />
    public sealed override void DoingConnect()
    {
        base.DoingConnect();
        if (ContractType is not null)
            Catalog.FindByFullName<ApplicationContractBuildingBlock>(ContractType.FullName)?.DeclareRelevance(this, true);
    }
}

/// <summary>A command handler with one write entry.</summary>
public sealed class CommandHandlerBuildingBlock : ApplicationServiceBuildingBlock
{
    internal CommandHandlerBuildingBlock(BusinessTypeShape shape, BuildingBlockCatalog catalog, Type? contractType)
        : base(shape, BuildingBlockKind.CommandHandler, catalog, contractType) { }
}

/// <summary>A query handler with one read entry.</summary>
public sealed class QueryHandlerBuildingBlock : ApplicationServiceBuildingBlock
{
    internal QueryHandlerBuildingBlock(BusinessTypeShape shape, BuildingBlockCatalog catalog, Type? contractType)
        : base(shape, BuildingBlockKind.QueryHandler, catalog, contractType) { }
}

/// <summary>A collection of HTTP-only operations on one resource.</summary>
public sealed class ResourceServiceBuildingBlock : ApplicationServiceBuildingBlock
{
    internal ResourceServiceBuildingBlock(BusinessTypeShape shape, BuildingBlockCatalog catalog)
        : base(shape, BuildingBlockKind.ResourceService, catalog) { }
}
