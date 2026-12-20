using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.ApplicationRoles;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.Results;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Facades;
using Monica.DataChannel.Metrics;
using Monica.DataChannel.Services;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Registers host-scoped data-channel composition, management, initialization, and endpoints.
/// </summary>
public class ModuleDataChannel : MonicaModule<ModuleDataChannelOption>, IManagementApiModule
{
    internal const string CHANNEL_SETUP_FEATURE = "channel-setup";

    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(DataChannelPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(DataChannelPermissions.View);
                permissions.Execute(DataChannelPermissions.Operate, PermissionTraits.HostControl);
                permissions.Write(DataChannelPermissions.Manage, PermissionTraits.Destructive);
                permissions.Execute(DataChannelPermissions.Debug, PermissionTraits.Sensitive | PermissionTraits.HostControl);
            }, typeof(ModuleDataChannel)));
        module.Require<ModuleHostedService>();
        module.Require<ModuleResultEnvelope>();
        module.RequireFeature(CHANNEL_SETUP_FEATURE);
    }

    /// <inheritdoc />
    public override void ValidateOptions(ModuleDataChannelOption options, string? profileName)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.RecentExceptionToKeep);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.InitThreadCount);
    }

    public override void ConfigureServices(ModuleContext<ModuleDataChannelOption> context)
    {
        var services = context.Services;
        services.TryAddSingleton<DataChannelInitializationContext>();
        services.TryAddSingleton<DataChannelRuntime>();
        services.AddSingleton<IRoleLifecycleParticipant>(provider => provider.GetRequiredService<DataChannelRuntime>());
        services.TryAddSingleton<IDataChannelRegistrar>(provider => provider.GetRequiredService<DataChannelRuntime>());
        services.TryAddSingleton<IDataChannelManager>(provider => provider.GetRequiredService<DataChannelRuntime>());
        services.TryAddSingleton<IDataChannelLifecycle>(provider => provider.GetRequiredService<DataChannelRuntime>());
        services.TryAddSingleton<MessageMetrics>();
        services.AddScoped<DataChannelFacade>();
        services.AddHostedService(provider => new DataChannelInitializerService(
            provider.GetRequiredService<DataChannelRuntime>(),
            provider.GetRequiredService<DataChannelInitializationContext>(),
            provider.GetRequiredService<Monica.Core.ObservableInstance.Abstractions.IObservableInstanceRegistry>(),
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ModuleHostedServiceOption>>(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DataChannelInitializerService>>()));
        // Every setup is admitted independently before construction. This coordinator only sees admitted channels.
        context.Composition.AdmitHostedLifecycle(
            services.Last(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)), typeof(DataChannelInitializerService));
    }

    public override void ConfigureApplicationBuilder(WebModuleContext<ModuleDataChannelOption> context)
    {
        var app = context.ApplicationBuilder;
        var runtime = app.ApplicationServices.GetRequiredService<DataChannelRuntime>();
        runtime.PrepareAutomaticAsync(app).GetAwaiter().GetResult();
    }

    public override void ConfigureEndpoints(WebModuleContext<ModuleDataChannelOption> context)
    {
        var app = context.ApplicationBuilder;
        app.ApplicationServices.GetRequiredService<DataChannelRuntime>().ConfigureEndpoints(app);
    }

    /// <inheritdoc />
    public void MapManagementApi(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/channel-setups", async ([FromServices] DataChannelFacade service) =>
                (await service.GetSetupsAsync()).GetResponse())
            .RequirePermission(DataChannelPermissions.View)
            .WithName("DataChannel.ListSetups")
            .WithSummary("List data-channel setup lifecycle evidence");

        endpoints.MapGet("/channels",
            async ([FromServices] DataChannelFacade service) =>
            {
                var result = await service.GetChannelsStatusAsync();
                return result.GetResponse();
            })
            .RequirePermission(DataChannelPermissions.View)
            .WithName("DataChannel.List")
            .WithSummary("List data-channel status")
            .WithDescription("Returns a status snapshot for every data channel owned by the current host.");

        endpoints.MapGet("/channel/{id}/exceptions",
            async ([FromRoute] string id, [FromServices] DataChannelFacade service,
                CancellationToken cancellationToken, [FromQuery] int count = 10) =>
            {
                // Routing preserves escaped slashes inside a single path segment.
                var channelId = id.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);
                return (await service.GetChannelExceptionsAsync(channelId, count, cancellationToken)).GetResponse();
            })
            .RequirePermission(DataChannelPermissions.View)
            .WithName("DataChannel.GetExceptions")
            .WithSummary("Get data-channel exceptions")
            .WithDescription("Returns recent exceptions for the channel. The default count is 10.");

        endpoints.MapGet("/channels/exceptions/summary",
            async ([FromServices] DataChannelFacade service) =>
            {
                var result = await service.GetExceptionSummaryAsync();
                return result.GetResponse();
            })
            .RequirePermission(DataChannelPermissions.View)
            .WithName("DataChannel.GetExceptionSummary")
            .WithSummary("Get the data-channel exception summary")
            .WithDescription("Returns aggregate exception statistics for data channels owned by the current host.");
    }
}

public static class ModuleDataChannelBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds the DataChannel module to the current Monica host.
        /// </summary>
        /// <param name="action">An optional callback that configures retention and initialization.</param>
        /// <returns>The host-bound DataChannel registration.</returns>
        public ModuleRegistration<ModuleDataChannel, ModuleDataChannelOption> AddDataChannel(
            Action<ModuleDataChannelOption>? action = null)
        {
            return builder.AddModule<ModuleDataChannel, ModuleDataChannelOption>(action);
        }
    }

    extension(ModuleRegistration<ModuleDataChannel, ModuleDataChannelOption> registration)
    {
        /// <summary>
        /// Adds a singleton setup that contributes pipelines owned by the current host.
        /// </summary>
        /// <typeparam name="TSetup">The host-owned pipeline setup.</typeparam>
        /// <returns>The same host-bound registration.</returns>
        /// <remarks>
        /// Automatic setups declare during host composition, before their pipelines are materialized.
        /// Manual setups remain unconstructed until explicitly started through IDataChannelLifecycle.
        /// A successful declaration is retained for subsequent starts and restarts.
        /// Repeated calls for the same setup type have no additional effect. Channel identifiers must be unique
        /// across every setup contributed to the host.
        /// </remarks>
        public ModuleRegistration<ModuleDataChannel, ModuleDataChannelOption> UseSetup<TSetup>()
            where TSetup : class, IDataChannelSetup
        {
            return registration
                .ConfigureServices(context =>
                {
                    var existing = context.Services.Where(descriptor => descriptor.ServiceType == typeof(DataChannelSetupRegistration))
                        .Select(descriptor => (DataChannelSetupRegistration)descriptor.ImplementationInstance!)
                        .SingleOrDefault(setup => setup.ImplementationType == typeof(TSetup));
                    if (existing is not null)
                    {
                        if (existing.RegistrationOwner != context.RegistrationOwner)
                            throw new InvalidOperationException($"Data-channel setup '{typeof(TSetup).FullName}' has conflicting registration owners.");
                        return;
                    }
                    var mode = context.Application.TypeActivation!.GetActivation(
                        typeof(TSetup), TypeActivationKind.DataChannel, context.RegistrationOwner);
                    context.Services.AddSingleton(new DataChannelSetupRegistration(typeof(TSetup), context.RegistrationOwner, mode));
                    context.Application.RecordActivation(new ResourceActivation
                    {
                        Key = $"DataChannel:setup:{typeof(TSetup).FullName}",
                        ImplementationType = typeof(TSetup),
                        RegistrationOwner = context.RegistrationOwner,
                        Kind = TypeActivationKind.DataChannel,
                        Mode = mode,
                        ModuleType = typeof(ModuleDataChannel),
                        ReasonCode = mode == ActivationMode.Automatic ? ResourceActivationReasonCode.DataChannelSetupAllowed : ResourceActivationReasonCode.DataChannelSetupHeld,
                        Reason = mode == ActivationMode.Automatic ? "Setup may declare and materialize channels."
                            : "Setup is held before construction; its channel factories and endpoints are not materialized."
                    });
                    if (mode != ActivationMode.Disabled)
                    {
                        context.Services.TryAddSingleton<TSetup>();
                        if (mode == ActivationMode.Automatic)
                            context.Services.AddSingleton<IDataChannelSetup>(provider => provider.GetRequiredService<TSetup>());
                    }
                })
                .SatisfyFeature(ModuleDataChannel.CHANNEL_SETUP_FEATURE);
        }
    }
}

/// <summary>
/// Configuration options for the DataChannel module.
/// Defines host-specific settings and module-level behavior for data channels.
/// </summary>
public class ModuleDataChannelOption : ModuleOptions<ModuleDataChannel>
{
    /// <summary>
    /// Gets or sets each channel's shared observable history capacity, including ordinary records and exceptions.
    /// The default is 10 and the value must be positive; lifetime counters survive trimming and clearing.
    /// </summary>
    public int RecentExceptionToKeep { get; set; } = 10;

    /// <summary>
    /// Gets or sets the maximum number of channels initialized concurrently. The default is 10 and the value must be positive.
    /// </summary>
    public int InitThreadCount { get; set; } = 10;
}
