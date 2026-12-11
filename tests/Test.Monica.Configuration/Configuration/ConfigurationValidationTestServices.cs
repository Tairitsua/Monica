using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using Monica.Configuration.Models;

namespace Test.Monica.Configuration;

internal static class ConfigurationValidationTestServices
{
    internal static ConfigurationLocalDefinitionRegistry CreateLocalRegistry(params Type[] types)
    {
        var scanner = new ConfigurationDefinitionScanner(new ConfigurationSchemaHasher());
        var registry = new ConfigurationLocalDefinitionRegistry();
        registry.RegisterRange(types.Select(type => new ConfigurationDefinitionRegistration(type, scanner.Scan(type))));
        return registry;
    }

    internal static void AddCoreServices(IServiceCollection services)
    {
        services.AddLogging();
        services.AddSingleton(CreateLocalRegistry());
        services.AddSingleton<ConfigurationObjectMaterializer>();
        services.AddSingleton<ConfigurationValidator>();
    }
}
