using Monica.EventBus.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Monica.Authority.Identity.Abstractions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Services;
using Monica.EventBus.Services.Support;
using Monica.StateStore.Abstractions;
using Monica.Testing.Doubles;

namespace Monica.Testing.Hosting;

/// <summary>
/// Registers deterministic boundary doubles for sociable Monica tests.
/// </summary>
public static class DefaultSeams
{
    /// <summary>
    /// Applies Monica's standard test seams.
    /// </summary>
    public static IServiceCollection AddMonicaTestSeams(this IServiceCollection services)
    {
        services.RemoveAll<IHttpClientFactory>();
        services.AddSingleton<IHttpClientFactory, TestHttpClientFactory>();

        services.AddXunitTestOutputLogging();

        services.RemoveAll<ICurrentUser>();
        services.AddSingleton<ICurrentUser, TestCurrentUser>();

        services.TryAddSingleton(TimeProvider.System);

        services.RemoveAll<IEventHandlerInvoker>();
        services.AddSingleton<IEventHandlerInvoker, EventHandlerInvoker>();

        services.RemoveAll<IEventSubscriptionRegistry>();
        services.TryAddSingleton<EventSubscriptionRegistry>();
        services.AddSingleton<IEventSubscriptionRegistry>(sp => sp.GetRequiredService<EventSubscriptionRegistry>());

        services.RemoveAll<IDistributedStateStore>();
        services.AddSingleton<IDistributedStateStore, InMemoryDistributedStateStore>();

        services.RemoveAll<RecordingEventBus>();
        services.RemoveAll<IEventBus>();
        services.RemoveAll<IEventTransport>();
        // A recording transport stands in for the default broker unless a host already selected a provider.
        if (!services.Any(d => d.ServiceType == typeof(EventTransportRegistration)
            && d.ImplementationInstance is EventTransportRegistration { ServiceKey: null }))
            services.AddSingleton(new EventTransportRegistration(null, EventTransportLocality.CrossHost));
        services.AddSingleton<RecordingEventBus>();
        services.AddSingleton<IEventTransport>(sp => sp.GetRequiredService<RecordingEventBus>());
        services.AddScoped<IEventBus>(sp => new ScopedEventBusGateway(
            sp.GetRequiredService<RecordingEventBus>(), sp.GetRequiredService<IEventMessageFactory>(), sp));

        return services;
    }
}
