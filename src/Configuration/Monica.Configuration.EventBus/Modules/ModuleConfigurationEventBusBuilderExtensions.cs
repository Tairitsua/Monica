using Monica.Core.Modularity.Abstractions;
using Monica.EventBus.Abstractions;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions that attach the EventBus bridge to Monica.Configuration.
/// </summary>
public static class ModuleConfigurationEventBusBuilderExtensions
{
    /// <summary>
    /// Registers the optional EventBus bridge to deliver Monica configuration reload signals to each subscribed host.
    /// </summary>
    /// <remarks>The selected distributed EventBus must support per-instance subscriptions.</remarks>
    /// <param name="module">The Configuration registration that will include the EventBus bridge.</param>
    /// <param name="action">Optional bridge option configuration.</param>
    /// <returns>The original Configuration registration for further composition.</returns>
    public static ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption> UseEventBus(
        this ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption> module,
        Action<ModuleConfigurationEventBusOption>? action = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        return module.Include<ModuleConfigurationEventBus, ModuleConfigurationEventBusOption>(
            bridge => bridge.Configure(action));
    }

    /// <summary>
    /// Registers the EventBus bridge and binds it to a keyed distributed EventBus provider.
    /// </summary>
    /// <remarks>The selected distributed EventBus must support per-instance subscriptions.</remarks>
    /// <param name="module">The Configuration registration that will include the EventBus bridge.</param>
    /// <param name="serviceKey">The keyed <see cref="IEventBus"/> service key.</param>
    /// <param name="action">Optional bridge option configuration.</param>
    /// <returns>The original Configuration registration for further composition.</returns>
    public static ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption> UseEventBus(
        this ModuleRegistration<ModuleConfiguration, ModuleConfigurationOption> module,
        string serviceKey,
        Action<ModuleConfigurationEventBusOption>? action = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceKey);

        return module.UseEventBus(options =>
        {
            action?.Invoke(options);
            options.ServiceKey = serviceKey;
        });
    }
}
