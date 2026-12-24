using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using Monica.Configuration.Models;

namespace Test.Monica.Configuration;

internal static class ConfigurationValidationTestServices
{
    internal static void AddCoreServices(IServiceCollection services)
    {
        services.AddLogging();
        services.AddSingleton<ConfigurationTargetReader>();
        services.AddSingleton<ConfigurationObjectMaterializer>();
        services.AddSingleton<ConfigurationValidator>();
    }
}
