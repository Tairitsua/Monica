using Monica.Core.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Providers.InProcess;
using Monica.EventBus.Models;
using Monica.EventBus.Providers.NoOp;
using Monica.EventBus.Services;
using Monica.EventBus.Services.Support;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleEventBusBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the EventBus module.
        /// </summary>
        public ModuleRegistration<ModuleEventBus, ModuleEventBusOption> AddEventBus(Action<ModuleEventBusOption>? action = null)
        {
            return builder.AddModule<ModuleEventBus, ModuleEventBusOption>(action);
        }
    }
}

public class ModuleEventBus : MonicaModule<ModuleEventBusOption>
{
    private readonly EventBusAutoDiscovery _autoDiscovery = new();

    public override void ConfigureServices(ModuleContext<ModuleEventBusOption> context)
    {
        var services = context.Services;
        // Register core EventBus services (shared across all EventBus instances)
        services.AddSingleton<EventSubscriptionRegistry>();
        services.AddSingleton<Monica.Core.ObservableInstance.Models.IRuntimeResourceSource>(sp =>
            sp.GetRequiredService<EventSubscriptionRegistry>());
        services.AddSingleton<IEventSubscriptionRegistry>(sp => sp.GetRequiredService<EventSubscriptionRegistry>());
        services.AddSingleton<ITopicSubscriptionStatusStore, TopicSubscriptionStatusStore>();
        services.AddSingleton<IEventHandlerInvoker, EventHandlerInvoker>();
        services.AddScoped<EventDeliveryContext>();
        services.AddScoped<IEventDeliveryContext>(sp => sp.GetRequiredService<EventDeliveryContext>());
        services.AddScoped<EventBatchDeliveryContext>();
        services.AddScoped<IEventBatchDeliveryContext>(sp => sp.GetRequiredService<EventBatchDeliveryContext>());
        services.AddSingleton<IEventMessageFactory, EventMessageFactory>();
        services.AddSingleton<IEventReceiveDispatcher, EventReceiveDispatcher>();
        services.AddSingleton<EventMessageRetryPolicy>();
        services.AddSingleton(_autoDiscovery);
        services.AddHostedService<EventBusAutoDiscoveryLifecycle>();
        context.Composition.AdmitHostedLifecycle(
            services.Last(descriptor => !descriptor.IsKeyedService && descriptor.ImplementationType == typeof(EventBusAutoDiscoveryLifecycle)),
            typeof(EventBusAutoDiscoveryLifecycle));
        context.Composition.OnServicesFinalized(static _ => { }, descriptors =>
        {
            if (!Option.DisableAutoDiscovery) _autoDiscovery.CollectRegisteredHandlers(descriptors);
            _autoDiscovery.CaptureRegistrationOwners(descriptors, context.Composition.GetServiceRegistrationOwner);
        });
    }

    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleExecutionPipeline>();
        module.Require<ModuleJsonSerialization>();
    }

    /// <inheritdoc />
    public override void DeclareTypeDiscovery(TypeDiscoveryPlan<ModuleEventBusOption> discovery)
    {
        var handlers = TypeQuery.ClosedClass.And(TypeQuery.AnyOf(
            TypeQuery.All.ImplementsOpenGeneric(typeof(IEventHandler<>)),
            TypeQuery.All.ImplementsOpenGeneric(typeof(IBatchEventHandler<>))));
        discovery.Match(
            handlers,
            (context, matches) =>
            {
                foreach (var match in matches)
                {
                    if (Application.TypeActivation?.GetActivation(match.Type, TypeActivationKind.Service) == ActivationMode.Disabled)
                        continue;

                    context.Registrations.TryAdd(ServiceDescriptor.Transient(match.Type, match.Type));
                    foreach (var contract in match.OpenGenericInterfaces)
                        context.Registrations.Add(ServiceDescriptor.Transient(contract.ClosedInterface, match.Type));

                    if (Option.DisableAutoDiscovery) continue;
                    try
                    {
                        _autoDiscovery.Collect(match.Type);
                    }
                    catch (InvalidOperationException ex)
                    {
                        throw new InvalidOperationException(
                            $"Failed to register event handler '{match.Type.GetCleanFullName()}': {ex.Message}", ex);
                    }
                }
            });
    }
}

public static class ModuleEventBusRegistrationExtensions
{
    /// <summary>Selects awaited in-process dispatch. Durable sends require a single-host store.</summary>
    public static ModuleRegistration<ModuleEventBus, ModuleEventBusOption> UseInProcess(
        this ModuleRegistration<ModuleEventBus, ModuleEventBusOption> module, string? serviceKey = null)
        => module.UseProvider<InProcessEventBus>(EventTransportLocality.InProcess, serviceKey);

    /// <summary>Registers an event provider and its prepared-message transport under one stable key.</summary>
    /// <remarks>Use the same binding on every host that drains a given store. A named provider accepts
    /// its key as a constructor argument. Unkeyed publication selects the default provider only.</remarks>
    public static ModuleRegistration<ModuleEventBus, ModuleEventBusOption> UseProvider<TProvider>(
        this ModuleRegistration<ModuleEventBus, ModuleEventBusOption> module,
        EventTransportLocality locality, string? serviceKey = null)
        where TProvider : EventBusBase, IEventTransport
    {
        if (serviceKey is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(serviceKey);
            module.RecordKeyedServiceKey(serviceKey);
        }
        module.ConfigureServices(context =>
        {
            var services = context.Services;
            if (services.Any(d => d.ServiceType == typeof(EventTransportRegistration)
                    && d.ImplementationInstance is EventTransportRegistration route && route.ServiceKey == serviceKey))
                throw new InvalidOperationException($"Event bus '{serviceKey ?? "default"}' is already configured.");
            services.AddSingleton(new EventTransportRegistration(serviceKey, locality));
            if (serviceKey is null)
            {
                services.AddSingleton<TProvider>();
                services.AddSingleton<IEventTransport>(sp => sp.GetRequiredService<TProvider>());
                services.AddScoped<IEventBus>(sp => new ScopedEventBusGateway(
                    sp.GetRequiredService<TProvider>(), sp.GetRequiredService<IEventMessageFactory>(), sp));
            }
            else
            {
                services.AddKeyedSingleton<TProvider>(serviceKey, (sp, _) =>
                    ActivatorUtilities.CreateInstance<TProvider>(sp, serviceKey));
                services.AddKeyedSingleton<IEventTransport>(serviceKey, (sp, _) => sp.GetRequiredKeyedService<TProvider>(serviceKey));
                services.AddKeyedScoped<IEventBus>(serviceKey, (sp, _) => new ScopedEventBusGateway(
                    sp.GetRequiredKeyedService<TProvider>(serviceKey), sp.GetRequiredService<IEventMessageFactory>(), sp, serviceKey));
            }
        });
        return module;
    }

    /// <summary>Discards ordinary notifications for tests. Durable publication requires a real transport.</summary>
    public static ModuleRegistration<ModuleEventBus, ModuleEventBusOption> UseNoOp(
        this ModuleRegistration<ModuleEventBus, ModuleEventBusOption> module)
        => module.ConfigureServices(context =>
        {
            context.Services.AddSingleton<NoOpEventBus>();
            context.Services.AddScoped<IEventBus>(sp => new ScopedEventBusGateway(
                sp.GetRequiredService<NoOpEventBus>(), sp.GetRequiredService<IEventMessageFactory>(), sp));
        });
}

public class ModuleEventBusOption : ModuleOptions<ModuleEventBus>
{
    /// <summary>
    /// Gets or sets the number of retries after the first failed distributed receive attempt.
    /// Defaults to one (two attempts in total); zero disables retries. Must be nonnegative.
    /// Native Kafka applies this budget to all processing failures, including business exceptions,
    /// timeouts, deserialization failures and handler cancellation. Transport shutdown stops processing
    /// without acknowledging the message. On exhaustion the provider applies its configured failure action.
    /// In-process events and Outbox publishing have separate semantics.
    /// The budget is per transport delivery and resets after broker redelivery or process restart.
    /// </summary>
    public int MessageRetryCount { get; set; } = 1;

    /// <summary>
    /// Disables automatic subscriptions for single and batch handlers. Defaults to false.
    /// </summary>
    /// <remarks>
    /// Discovered handlers remain available for explicit resolution. Earlier concrete registrations take precedence.
    /// When automatic handlers are discovered, the container must expose <see cref="IServiceProviderIsService"/>
    /// so discovery can inspect registrations without activating handlers. Disabled or empty discovery does
    /// not require the inspector. Construction and asynchronous scope disposal occur during delivery.
    /// Handlers retain the application registration owner captured from their finalized service
    /// descriptors. Conflicting owners, including mixed owned and unowned registrations, stop composition.
    /// Concrete closed generic handler types explicitly exposed in DI participate in the same discovery;
    /// open generic templates and interface-only registrations do not identify a concrete subscription.
    /// </remarks>
    public bool DisableAutoDiscovery { get; set; }
}
