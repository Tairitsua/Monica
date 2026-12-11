using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Stores.File;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;

namespace Monica.Configuration.Bootstrap;

/// <summary>Provides the file-backed configuration store declaration.</summary>
public static class MonicaConfigurationInputPlanBuilderExtensions
{
    /// <summary>Selects file storage for Managed definitions and their metadata and audit records.</summary>
    public static MonicaConfigurationInputPlanBuilder UseFileConfigurationStore(this MonicaConfigurationInputPlanBuilder builder,
        Action<ConfigurationFileStoreOptions>? configure = null)
    {
        var options = new ConfigurationFileStoreOptions();
        configure?.Invoke(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.RootDirectory);
        var directory = options.RootDirectory;
        return builder.UseStore(module => ConfigureFileStore(module, directory));
    }

    internal static void ConfigureFileStore(ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption> module, string directory)
    {
        module.ConfigureBuilder(context =>
        {
            var path = Path.GetFullPath(directory, context.HostApplicationBuilder.Environment.ContentRootPath);
            context.HostApplicationBuilder.Services.Replace(ServiceDescriptor.Singleton<IConfigurationStore>(
                _ => new FileConfigurationStore(Options.Create(new ConfigurationFileStoreOptions { RootDirectory = path }))));
        });
    }
}
