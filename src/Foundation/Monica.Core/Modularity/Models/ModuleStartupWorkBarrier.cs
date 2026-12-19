namespace Monica.Core.Modularity.Models;

/// <summary>
/// Selects the service-registration boundary at which Monica joins isolated work and publishes its results.
/// </summary>
/// <remarks>Work is eligible immediately. All workers finish before <c>AddMonica</c> returns.</remarks>
public enum ModuleStartupWorkBarrier
{
    /// <summary>
    /// Work must complete before Monica commits the previously computed type-discovery matches.
    /// </summary>
    BeforeTypeDiscovery = 0,

    /// <summary>
    /// Work must complete before post-service configuration begins and may finish earlier.
    /// </summary>
    BeforePostConfigureServices = 1,

    /// <summary>
    /// Work must complete before <c>AddMonica(...)</c> returns and the host service provider can be built.
    /// </summary>
    BeforeServiceRegistrationCompletion = 2
}
