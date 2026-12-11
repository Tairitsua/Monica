using Microsoft.Extensions.Configuration;
using Monica.Configuration.Models;
using Monica.Core.Configuration;

namespace Monica.Configuration.Services.Support;

internal sealed class ConfigurationEffectiveValueSeedFactory(
    ConfigurationRuntimeContext runtimeContext,
    ConfigurationObjectMaterializer materializer,
    ConfigurationSnapshot? managedSeed = null)
{
    internal string CreateSeedJson(ConfigurationDefinition definition) =>
        managedSeed is null ? "{}" : materializer.ReadConfigurationJson(definition, managedSeed);

    internal bool HasProvisioningSeed(ConfigurationDefinition definition) =>
        managedSeed?.Contributions.Any(provider => provider.Contains(definition.SectionPath)) == true;

    internal string CreateEffectiveJson(ConfigurationDefinition definition) =>
        materializer.Snapshot(definition, materializer.Materialize(definition, runtimeContext.Configuration));

}
