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
    private readonly Action<ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption>> _store;
    private readonly string? _seedFile;

    internal MonicaConfigurationInputPlan(Action<ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption>> store,
        string? seedFile, ConfigurationSectionPathConvention convention)
    {
        _store = store;
        _seedFile = seedFile;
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
        _store(module);
        module.ConfigureBuilder(context =>
        {
            var host = context.HostApplicationBuilder;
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
