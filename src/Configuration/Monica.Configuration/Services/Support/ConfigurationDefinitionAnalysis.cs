using Monica.Configuration.Models;

namespace Monica.Configuration.Services.Support;

/// <summary>
/// Holds the validated batch passed from the worker to the serial registration callback.
/// </summary>
internal sealed record ConfigurationDefinitionAnalysis(
    IReadOnlyList<ConfigurationDefinitionRegistration> Registrations,
    IReadOnlyList<ConfigurationSectionPathConflict> SectionPathConflicts);

/// <summary>
/// Couples a scanned definition to the CLR options type that must be bound after analysis completes.
/// </summary>
internal sealed record ConfigurationDefinitionRegistration(
    Type OptionsType,
    ConfigurationDefinition Definition);

/// <summary>
/// Identifies two definitions that intentionally share one Microsoft configuration section.
/// </summary>
internal sealed record ConfigurationSectionPathConflict(
    ConfigurationDefinition Existing,
    ConfigurationDefinition Duplicate);
