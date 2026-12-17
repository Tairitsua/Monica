using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.Mediator;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Services.Support;
using Monica.Core.TypeDiscovery.Models;
using Monica.Core.TypeDiscovery.Abstractions;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleMediatorBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the Mediator module.
        /// </summary>
        public ModuleRegistration<ModuleMediator, ModuleMediatorOption> AddMediator(
            Action<ModuleMediatorOption>? action = null)
        {
            return builder.AddModule<ModuleMediator, ModuleMediatorOption>(action);
        }
    }
}

public class ModuleMediator : MonicaModule<ModuleMediatorOption>
{
    public override void ConfigureServices(ModuleContext<ModuleMediatorOption> context)
    {
        context.Services.TryAddTransient<IMediator, Mediator>();
        if (Application.TypeActivation is not Monica.Core.ApplicationRoles.IRoleHealthStateProvider
            && Application.TypeActivation is not { SuspendedWorkloadOwners.Count: > 0 }) return;
        var admission = new MediatorHandlerAdmission();
        context.Services.AddSingleton(admission);
        context.Composition.OnServicesFinalized(_ => { }, descriptors =>
        {
            foreach (var descriptor in descriptors)
            {
                var service = descriptor.ServiceType;
                if (descriptor.IsKeyedService || !service.IsGenericType
                    || service.GetGenericTypeDefinition() != typeof(IRequestHandler<,>)) continue;
                var implementation = descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType()
                    ?? typeof(object);
                admission.Record(service, implementation, context.Composition.GetServiceRegistrationOwner(descriptor));
            }
        });
    }

    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleExecutionPipeline>();
    }

    public override void DeclareTypeDiscovery(TypeDiscoveryPlan<ModuleMediatorOption> discovery)
    {
        discovery.Match(
            TypeQuery.ConcreteClass.ImplementsOpenGeneric(typeof(IRequestHandler<,>)),
            (context, matches) =>
            {
                foreach (var match in matches)
                {
                    if (Application.TypeActivation?.GetActivation(match.Type, TypeActivationKind.RequestHandler) == ActivationMode.Disabled) continue;
                    RegisterRequestHandlers(context.Registrations, match);
                }
            });
    }

    private static void RegisterRequestHandlers(
        ModuleServiceRegistrationWriter registrations,
        BusinessTypeMatch match)
    {
        var implementationType = match.Type;

        if (implementationType.IsGenericTypeDefinition)
        {
            foreach (var serviceType in match.OpenGenericInterfaces)
            {
                registrations.TryAdd(ServiceDescriptor.Transient(
                    serviceType.ClosedInterface.GetGenericTypeDefinition(),
                    implementationType));
            }

            return;
        }

        registrations.TryAdd(ServiceDescriptor.Transient(implementationType, implementationType));
        foreach (var serviceType in match.OpenGenericInterfaces)
            registrations.TryAdd(ServiceDescriptor.Transient(serviceType.ClosedInterface, implementationType));
    }
}

public class ModuleMediatorOption : ModuleOptions<ModuleMediator>;
