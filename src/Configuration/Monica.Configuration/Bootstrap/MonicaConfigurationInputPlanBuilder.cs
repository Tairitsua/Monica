using Monica.Configuration.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;

namespace Monica.Configuration.Bootstrap;

/// <summary>Declares the store and explicit JSON file ownership of Managed definitions.</summary>
public sealed class MonicaConfigurationInputPlanBuilder
{
    private readonly List<ManagedJsonConfigurationSourceRegistration> _managedJsonSources = [];
    private Action<ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption>>? _store;
    private string? _managedSeedJsonFile;
    private string _metadataDirectory = ".monica-config";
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

    /// <summary>Registers a writable JSON file with a stable source key and explicit definition or section mapping.</summary>
    /// <remarks>When the plan contains just one JSON file and no store, that file owns every Managed definition.
    /// With several files every definition must be assigned. A selected store owns all otherwise unmapped definitions.
    /// Saving rewrites the entire file as indented JSON. Other sections keep their values, but comments and formatting are lost.</remarks>
    public MonicaConfigurationInputPlanBuilder AddManagedJsonFile(string path, bool optional = true,
        bool reloadOnChange = true, Action<ManagedJsonConfigurationSourceOptions>? configure = null)
    {
        EnsureOpen();
        var source = ManagedJsonConfigurationSourceRegistration.Create(path, optional, reloadOnChange, configure);
        if (_managedJsonSources.Any(existing => string.Equals(existing.SourceKey, source.SourceKey, StringComparison.OrdinalIgnoreCase)
            || string.Equals(existing.Path, source.Path, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Duplicate managed JSON source '{source.SourceKey}'.");
        if (string.Equals(source.SourceKey, "monica:effective", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The JSON source key is reserved for the Monica Store.");
        _managedJsonSources.Add(source);
        return this;
    }

    /// <summary>Sets the metadata and audit directory for a JSON-only plan. Defaults to .monica-config under the content root.</summary>
    public MonicaConfigurationInputPlanBuilder UseManagedJsonMetadataDirectory(string directory)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _metadataDirectory = directory;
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
        if (_store is null && _managedJsonSources.Count == 0)
            throw new InvalidOperationException("Select a configuration store or register a managed JSON file.");
        return new MonicaConfigurationInputPlan(_store, _managedJsonSources.ToArray(), _managedSeedJsonFile, _metadataDirectory, _convention);
    }

    private void EnsureOpen()
    {
        if (_isSealed) throw new InvalidOperationException("The configuration input plan is sealed.");
    }
}
