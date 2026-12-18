using Monica.Core.Diagnostics;
using Microsoft.Extensions.Logging;
using Monica.Core.TypeDiscovery.Models;
using Monica.Modules;
using Monica.BuildingBlocks.Services.Support;
using Monica.Repository.Entity.Abstractions;

namespace Monica.BuildingBlocks.Models;

/// <summary>
/// Describes a repository implementation and its managed entity.
/// </summary>
public class RepositoryBuildingBlock : BuildingBlock
{
    internal RepositoryBuildingBlock(BusinessTypeShape shape, BuildingBlockCatalog catalog)
        : base(shape, BuildingBlockKind.Repository, catalog)
    {
    }

    protected override bool ShouldAnalyzeConstructorDependencies => true;

    /// <summary>
    /// Gets or sets whether the repository represents historical entity data.
    /// </summary>
    public bool IsHistoryRepo { get; set; }

    /// <summary>
    /// Gets or sets the entity type managed by the repository.
    /// </summary>
    public Type EntityType { get; set; } = null!;

    protected override BuildingBlockNamingRule? DefaultConventionOption()
    {
        return new BuildingBlockNamingRule
        {
            Prefix = "Repository"
        };
    }

    internal static BuildingBlock Create(
        BusinessTypeShape shape,
        BuildingBlockCatalog catalog,
        Type entityType)
    {
        var unit = new RepositoryBuildingBlock(shape, catalog);
        unit.CheckMode();
        unit.EntityType = entityType;
        unit.IsHistoryRepo = shape.Type.Name.EndsWith("History", StringComparison.Ordinal);

        return unit;
    }

    public override void DoingConnect()
    {
        if (Catalog.FindByFullName(EntityType.FullName) is not { } entityUnit)
        {
            var alertMessage =
                $"Repository building block {this} could not associate entity {EntityType.GetCleanFullName()}; " +
                $"the entity may not derive from a supported {nameof(Entity)} base type.";
            Alerts.Add(new BuildingBlockAlert
            {
                Level = EAlertLevel.Warning,
                Message = alertMessage,
                Source = "EntityTypeAssociation"
            });
            Logger.LogWarning(alertMessage);
            base.DoingConnect();
            return;
        }

        DeclareRelevance(entityUnit, true);
        entityUnit.DeclareRelevance(this);
        base.DoingConnect();
    }
}
