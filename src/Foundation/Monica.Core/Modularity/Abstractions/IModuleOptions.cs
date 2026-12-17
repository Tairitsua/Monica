namespace Monica.Core.Modularity.Abstractions;

/// <summary>
/// Marks a module's single primary startup-frozen option object.
/// </summary>
public interface IModuleOptions
{
}

/// <summary>
/// Internal host-context binding contract implemented by Monica module options.
/// </summary>
internal interface IModuleOptionsContext
{
    /// <summary>
    /// Binds the option instance to the host that owns it.
    /// </summary>
    /// <param name="application">The owning Monica application.</param>
    void Bind(MonicaApplication application);

    /// <summary>
    /// Sets the concrete module type currently applying an option contribution and returns the previous value.
    /// </summary>
    /// <param name="contributorModuleType">
    /// The contributing module type, or <see langword="null"/> for host-level contributions or outside finalization.
    /// </param>
    Type? SetContributorModule(Type? contributorModuleType);
}
