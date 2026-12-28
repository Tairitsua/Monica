using Monica.Configuration.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;

namespace Monica.Configuration.Bootstrap;

/// <summary>Declares the store and explicit JSON file ownership of Managed definitions.</summary>
public sealed class MonicaConfigurationInputPlanBuilder
{
    private Action<ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption>>? _store;
    private string? _managedSeedJsonFile;
    private ConfigurationSectionPathConvention _convention = ConfigurationSectionPathConvention.ShortTypeName;
    private bool _conventionConfigured;
    private bool _isSealed;

    internal MonicaConfigurationInputPlanBuilder() { }

    internal MonicaConfigurationInputPlanBuilder UseStore(Action<ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption>> configure)
    {
        EnsureOpen();
        if (_store is not null) throw new InvalidOperationException("Only one configuration store can be selected.");
        _store = configure;
        return this;
    }

    /// <summary>Selects the default definition section-path convention.</summary>
    public MonicaConfigurationInputPlanBuilder UseSectionPathConvention(ConfigurationSectionPathConvention convention)
    {
        EnsureOpen();
        if (_conventionConfigured) throw new InvalidOperationException("The section path convention is already declared.");
        _conventionConfigured = true;
        _convention = convention;
        return this;
    }

    /// <summary>Declares a raw provisioning file for initial store documents; it is not a runtime configuration provider.</summary>
    public MonicaConfigurationInputPlanBuilder AddManagedSeedJsonFile(string path)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (_managedSeedJsonFile is not null) throw new InvalidOperationException("A seed file is already declared.");
        _managedSeedJsonFile = path;
        return this;
    }

    internal MonicaConfigurationInputPlan Build()
    {
        EnsureOpen();
        _isSealed = true;
        if (_store is null) throw new InvalidOperationException("Select one Managed configuration store.");
        return new MonicaConfigurationInputPlan(_store, _managedSeedJsonFile, _convention);
    }

    private void EnsureOpen()
    {
        if (_isSealed) throw new InvalidOperationException("The configuration input plan is sealed.");
    }
}
