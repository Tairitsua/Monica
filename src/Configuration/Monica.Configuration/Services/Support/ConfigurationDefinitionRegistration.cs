using Monica.Configuration.Models;

namespace Monica.Configuration.Services.Support;

/// <summary>
/// Couples a scanned definition to the CLR options type that must be bound after analysis completes.
/// </summary>
internal sealed record ConfigurationDefinitionRegistration(
    Type OptionsType,
    ConfigurationDefinition Definition);
