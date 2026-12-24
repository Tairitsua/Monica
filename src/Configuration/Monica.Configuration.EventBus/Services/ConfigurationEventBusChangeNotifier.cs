using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.EventBus.Abstractions;
using Monica.Modules;

namespace Monica.Configuration.EventBus.Services;

/// <summary>
/// Publishes Monica configuration reload notifications to the distributed EventBus.
/// </summary>
internal sealed class ConfigurationEventBusChangeNotifier(
    IServiceScopeFactory serviceScopeFactory,
    IOptions<ModuleConfigurationEventBusOption> options)
    : IConfigurationChangeNotifier
{
    /// <inheritdoc />
    public string? Channel => options.Value.TopicName;

    /// <inheritdoc />
    public async Task NotifyAsync(ConfigurationReloadSignal signal, CancellationToken cancellationToken)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var currentOptions = options.Value;
        await ResolveEventBus(scope.ServiceProvider, currentOptions)
            .PublishAsync(signal, currentOptions.TopicName, cancellationToken);
    }

    internal static IEventBus ResolveEventBus(
        IServiceProvider serviceProvider,
        ModuleConfigurationEventBusOption options)
    {
        if (string.IsNullOrWhiteSpace(options.ServiceKey))
        {
            return serviceProvider.GetService<IEventBus>()
                ?? throw MissingDistributedEventBus(options);
        }

        return serviceProvider.GetKeyedService<IEventBus>(options.ServiceKey)
            ?? throw MissingDistributedEventBus(options);
    }

    private static InvalidOperationException MissingDistributedEventBus(ModuleConfigurationEventBusOption options)
    {
        var serviceKeyHint = string.IsNullOrWhiteSpace(options.ServiceKey)
            ? "the default service key"
            : $"service key '{options.ServiceKey}'";

        return new InvalidOperationException(
            $"{nameof(ModuleConfigurationEventBus)} requires an {nameof(IEventBus)} for {serviceKeyHint}. " +
            "Select a distributed EventBus provider with UseProvider before composing the host.");
    }
}
