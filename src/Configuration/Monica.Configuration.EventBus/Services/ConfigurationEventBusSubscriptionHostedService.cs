using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Abstractions.Internal;
using Monica.Modules;
using Monica.Configuration.Models;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;

namespace Monica.Configuration.EventBus.Services;

/// <summary>
/// Subscribes to distributed configuration reload signals and forwards them to the local receiver.
/// </summary>
internal sealed class ConfigurationEventBusSubscriptionHostedService(
    IServiceScopeFactory serviceScopeFactory,
    IOptions<ModuleConfigurationEventBusOption> options,
    IConfigurationReloadSignalReceiver receiver)
    : IHostedService
{
    private IEventSubscription? _subscription;

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var scope = serviceScopeFactory.CreateScope();
        var currentOptions = options.Value;
        var eventBus = ConfigurationEventBusChangeNotifier.ResolveDistributedEventBus(scope.ServiceProvider, currentOptions);
        _subscription = await eventBus.Subscriptions.SubscribeAsync(new EventSubscriptionDescriptor
        {
            ServiceKey = string.IsNullOrWhiteSpace(currentOptions.DistributedEventBusServiceKey)
                ? null : currentOptions.DistributedEventBusServiceKey,
            EventType = typeof(ConfigurationReloadSignal),
            TopicName = currentOptions.TopicName,
            Scope = EventSubscriptionScope.Distributed,
            ReceiveOnEachInstance = true,
            HandlerFactory = new ConfigurationReloadEventHandlerFactory(serviceScopeFactory, receiver),
            IsAutoDiscovered = false
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_subscription is null)
        {
            return;
        }

        await _subscription.DisposeAsync();
        _subscription = null;
    }
}
