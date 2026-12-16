using Monica.BuildingBlocks.Abstractions;
using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Serilog.Events;

namespace Monica.BuildingBlocks.Providers.Serilog;

/// <summary>
/// Provides Serilog configuration extensions for host-scoped Building Blocks metadata.
/// </summary>
public static class DynamicSourceContextLoggerConfigurationExtensions
{
    /// <summary>
    /// Adds BuildingBlockName from the catalog while preserving the original SourceContext category.
    /// </summary>
    /// <param name="enrichmentConfiguration">The Serilog enrichment configuration.</param>
    /// <param name="catalog">The building-block catalog resolved from the Monica host being configured.</param>
    /// <returns>The owning logger configuration.</returns>
    public static LoggerConfiguration WithDynamicSourceContext(
        this LoggerEnrichmentConfiguration enrichmentConfiguration,
        IBuildingBlockCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(enrichmentConfiguration);
        ArgumentNullException.ThrowIfNull(catalog);
        return enrichmentConfiguration.With(new DynamicSourceEnricher(catalog));
    }
}

/// <summary>
/// Enriches Serilog events with host-scoped building-block display metadata.
/// </summary>
public sealed class DynamicSourceEnricher(IBuildingBlockCatalog catalog) : ILogEventEnricher
{
    /// <summary>The optional building-block title. An explicit event property takes precedence.</summary>
    public const string BUILDING_BLOCK_NAME = "BuildingBlockName";

    /// <inheritdoc />
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        if (!logEvent.Properties.ContainsKey(BUILDING_BLOCK_NAME)
            && logEvent.Properties.TryGetValue(Constants.SourceContextPropertyName, out var source)
            && source is ScalarValue { Value: string category }
            && catalog.FindByFullName(category)?.MetadataTitle is { } title)
        {
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(BUILDING_BLOCK_NAME, title));
        }
    }
}
