namespace Monica.Core.Modularity.Abstractions;

/// <summary>
/// Base class for one module's startup-frozen options and host-default accessors.
/// </summary>
/// <typeparam name="TModule">The module strategy that owns this option type.</typeparam>
public abstract class ModuleOptions<TModule> : IModuleOptions, IModuleOptionsContext where TModule : IModule
{
    private MonicaApplication? _application;
    private Type? _currentContributorModuleType;

    /// <summary>
    /// Gets the application identity defaults owned by the current host.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown before the option is bound to a Monica host.</exception>
    protected IMonicaApplicationOptions Application =>
        _application?.Application
        ?? throw new InvalidOperationException($"{GetType().Name} has not been bound to a Monica host.");

    /// <summary>
    /// Gets the module-system defaults owned by the current host.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown before the option is bound to a Monica host.</exception>
    protected IMonicaModuleSystemOptions ModuleSystem =>
        _application?.ModuleSystem
        ?? throw new InvalidOperationException($"{GetType().Name} has not been bound to a Monica host.");

    /// <summary>
    /// Gets the concrete module type currently contributing to this option instance during module option finalization,
    /// or <see langword="null"/> for host-level contributions or outside option finalization.
    /// </summary>
    protected Type? CurrentContributorModuleType => _currentContributorModuleType;

    /// <summary>
    /// Binds host-owned defaults before developer configuration is applied.
    /// </summary>
    /// <param name="application">The owning Monica application.</param>
    void IModuleOptionsContext.Bind(MonicaApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);

        if (_application is not null && !ReferenceEquals(_application, application))
        {
            throw new InvalidOperationException($"{GetType().Name} is already bound to another Monica host.");
        }

        _application = application;
    }

    Type? IModuleOptionsContext.SetContributorModule(Type? contributorModuleType)
    {
        var previous = _currentContributorModuleType;
        _currentContributorModuleType = contributorModuleType;
        return previous;
    }
}
