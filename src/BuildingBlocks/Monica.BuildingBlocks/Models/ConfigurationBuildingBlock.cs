using Microsoft.Extensions.Options;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Core.TypeDiscovery.Models;
using Monica.Modules;
using Monica.BuildingBlocks.Services.Support;

namespace Monica.BuildingBlocks.Models;

/// <summary>
/// Classifies the options accessor used by a consumer. Accessor choice alone does not determine reload behavior.
/// </summary>
public enum EConfigurationUsageType
{
    /// <summary>
    /// The accessor could not be identified.
    /// </summary>
    Unknown,
    /// <summary>
    /// Uses <see cref="IOptions{T}"/>.
    /// </summary>
    Options,
    /// <summary>
    /// Uses <see cref="IOptionsSnapshot{T}"/>.
    /// </summary>
    Snapshot,
    /// <summary>
    /// Uses <see cref="IOptionsMonitor{T}"/>.
    /// </summary>
    Monitor
}

/// <summary>
/// Configuration class
/// </summary>
public class ConfigurationBuildingBlock : BuildingBlock
{
    private readonly HashSet<(BuildingBlock Consumer, EConfigurationUsageType Accessor)> _consumers = [];

    internal ConfigurationBuildingBlock(BusinessTypeShape shape, BuildingBlockCatalog catalog)
        : base(shape, BuildingBlockKind.Configuration, catalog)
    {
        DefinitionKey = shape.Type.FullName ?? shape.Type.Name;
    }

    /// <summary>
    /// Gets the Monica.Configuration definition key that corresponds to this options type.
    /// </summary>
    public string DefinitionKey { get; private set; }

    /// <summary>Ownership declared on the configuration class.</summary>
    public ConfigurationKind Ownership { get; private set; }

    /// <summary>Class-level declaration only. Property overrides belong to the configuration schema.</summary>
    public ConfigurationReloadBehavior DeclaredReloadBehavior { get; private set; }

    /// <summary>Distinct accessor types found in each discovered consumer's public constructors.</summary>
    public IReadOnlyCollection<(BuildingBlock Consumer, EConfigurationUsageType Accessor)> ConfigurationDependencies => _consumers;

    internal void RecordDependency(BuildingBlock consumer, EConfigurationUsageType accessor) =>
        _consumers.Add((consumer, accessor));

    protected override BuildingBlockNamingRule? DefaultConventionOption()
    {
        return new BuildingBlockNamingRule
        {
            Prefix = "Options"
        };
    }

    internal static BuildingBlock Create(
        BusinessTypeShape shape,
        BuildingBlockCatalog catalog,
        ConfigurationAttribute configuration)
    {
        var unit = new ConfigurationBuildingBlock(shape, catalog);
        unit.Ownership = configuration.Kind;
        unit.DeclaredReloadBehavior = configuration.ReloadBehavior;
        unit.CheckMode();
        unit.DefinitionKey = configuration.DefinitionKey ?? shape.Type.FullName ?? shape.Type.Name;
        unit.Title = configuration.DisplayName ?? unit.Title;
        unit.SetConfigurationDescription(configuration.Description);

        return unit;
    }
}
