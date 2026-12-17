using Monica.Authority.Identity.Abstractions;
using Monica.Authority.Identity.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Application.Abstractions;
using Monica.Application.Invocation;
using Monica.Application.Invocation.Abstractions;
using Monica.Application.Validation;
using Monica.Core;
using Monica.Core.Execution;
using Monica.Core.Mediator;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.TypeDiscovery.Models;

namespace Monica.Modules;

/// <summary>Composes use-case execution independently of HTTP exposure.</summary>
public static class ModuleApplicationBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>Registers mediator dispatch, dependency injection, authorization, and shared input validation.</summary>
        /// <remarks>Persistence and UnitOfWork remain explicit host choices. This module does not publish endpoints.</remarks>
        public ModuleRegistration<ModuleApplication, ModuleApplicationOption> AddApplication(Action<ModuleApplicationOption>? configure = null)
            => builder.AddModule<ModuleApplication, ModuleApplicationOption>(configure);
    }
}

/// <summary>Owns application execution prerequisites shared by local and HTTP adapters.</summary>
public class ModuleApplication : MonicaModule<ModuleApplicationOption>
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleMediator>();
        module.Require<ModuleDependencyInjection>();
        module.Require<ModuleAuthorization>();
        module.Require<ModuleExceptionHandling, ModuleExceptionHandlingOption>(
            options => options.AddExceptionMapper<ValidationExceptionMapper>());
        module.Require<ModuleExecutionPipeline, ModuleExecutionPipelineOption>(options => options.AddBehavior(
            typeof(ApplicationValidationBehavior<,>), ExecutionBehaviorOrder.Validation,
            descriptor => descriptor.Point == MediatorExecutionPoints.Request));
        module.Require<ModuleExecutionPipeline, ModuleExecutionPipelineOption>(options => options.AddBehavior(
            typeof(ApplicationOperationBehavior<,>), ExecutionBehaviorOrder.Diagnostics - 100,
            descriptor => descriptor.IsBusinessOperation));
    }

    /// <inheritdoc />
    public override void DeclareTypeDiscovery(TypeDiscoveryPlan<ModuleApplicationOption> discovery)
    {
        discovery.Match(TypeQuery.ClosedClass.AssignableTo<DomainService>(), (context, matches) =>
        {
            foreach (var match in matches)
            {
                var type = match.Type;
                if (type.IsGenericType || Application.TypeActivation?.GetActivation(type, TypeActivationKind.Service) == ActivationMode.Disabled)
                    continue;

                context.Registrations.TryAdd(ServiceDescriptor.Transient(type, type));
                foreach (var contract in match.Shape.Interfaces)
                {
                    // Inherited infrastructure and lifetime interfaces are not domain service contracts.
                    if (contract == typeof(IDisposable) || contract == typeof(IAsyncDisposable) ||
                        contract.IsAssignableFrom(type.BaseType) || contract.GetMethods().Length == 0)
                        continue;

                    context.Registrations.TryAdd(ServiceDescriptor.Transient(contract, type));
                }
            }
        });
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleApplicationOption> context)
    {
        context.Services.TryAddScoped<ICurrentUser, CurrentUser>();
        context.Services.Replace(ServiceDescriptor.Scoped<ILocalApiInvoker, ApplicationLocalApiInvoker>());
    }
}

/// <summary>Configures the transport-independent application execution graph.</summary>
public class ModuleApplicationOption : ModuleOptions<ModuleApplication>;
