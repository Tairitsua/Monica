using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

internal sealed class ConfigurationRuntimeValidationService(
    IConfigurationDefinitionRegistry definitions,
    ConfigurationValidator validator,
    ConfigurationObjectMaterializer materializer,
    ConfigurationRuntimeContext runtimeContext)
{
    internal ConfigurationValidationReport GetReport() =>
        new() { Issues = definitions.GetAll().SelectMany(definition => GetReport(definition.DefinitionKey).Issues).ToArray() };

    internal ConfigurationValidationReport GetReport(string definitionKey)
    {
        var definition = definitions.GetRequired(definitionKey);
        if (definition.Kind == ConfigurationKind.Startup)
            return runtimeContext.StartupOptions!.GetRequired(definition).ValidationReport;
        return new ConfigurationValidationReport
        {
            Issues = validator.Validate(materializer.Materialize(definition, runtimeContext.Configuration))
        };
    }
}
