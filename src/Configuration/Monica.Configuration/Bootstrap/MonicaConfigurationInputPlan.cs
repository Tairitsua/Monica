using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;
using Monica.Core.Configuration;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Modules;

namespace Monica.Configuration.Bootstrap;

/// <summary>Immutable input plan shared by Managed configuration runtime composition.</summary>
public sealed class MonicaConfigurationInputPlan
{
    private readonly Action<ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption>>? _store;
    private readonly IReadOnlyList<ManagedJsonConfigurationSourceRegistration> _sources;
    private readonly string? _seedFile;
    private readonly string _metadataDirectory;

    internal MonicaConfigurationInputPlan(Action<ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption>>? store,
        IReadOnlyList<ManagedJsonConfigurationSourceRegistration> sources, string? seedFile,
        string metadataDirectory, ConfigurationSectionPathConvention convention)
    {
        _store = store;
        _sources = sources;
        _seedFile = seedFile;
        _metadataDirectory = metadataDirectory;
        SectionPathConvention = convention;
    }

    internal ConfigurationSectionPathConvention SectionPathConvention { get; }

    /// <summary>Builds the plan without accessing configuration files or stores.</summary>
    public static MonicaConfigurationInputPlan Create(Action<MonicaConfigurationInputPlanBuilder> configure)
    {
        var builder = new MonicaConfigurationInputPlanBuilder();
        configure(builder);
        return builder.Build();
    }

    internal void ConfigureRuntime(ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption> module)
    {
        if (_store is null) MonicaConfigurationInputPlanBuilderExtensions.ConfigureFileStore(module, _metadataDirectory);
        else _store(module);
        module.ConfigureBuilder(context =>
        {
            var host = context.HostApplicationBuilder;
            var sources = _sources.Select(source => source with
            {
                PhysicalPath = Path.GetFullPath(source.Path, host.Environment.ContentRootPath)
            }).ToArray();
            if (sources.Select(source => source.PhysicalPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != sources.Length)
                throw new InvalidOperationException("A managed JSON file cannot be registered more than once.");
            ManagedJsonConfigurationSourceRegistry.Set(host.Configuration, sources, _store is null);
            foreach (var source in sources)
                host.Configuration.AddShapeAwareJsonFile(source.PhysicalPath!, source.Optional, source.ReloadOnChange);

            if (_seedFile is not null)
            {
                using var input = (ConfigurationRoot)new ConfigurationBuilder()
                    .SetBasePath(host.Environment.ContentRootPath)
                    .AddShapeAwareJsonFile(_seedFile, optional: true, reloadOnChange: false).Build();
                host.Services.AddSingleton(new ManagedConfigurationSeedInput(ConfigurationSnapshot.Capture(input)));
            }
        }, ModuleRegistrationOrder.AfterModule);
    }
}

internal sealed record ManagedConfigurationSeedInput(ConfigurationSnapshot Snapshot);
