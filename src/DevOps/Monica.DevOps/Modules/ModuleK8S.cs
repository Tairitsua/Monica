using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.DevOps.K8S.Abstractions;
using Monica.DevOps.K8S.Facades;
using Monica.DevOps.K8S.Models;
using Monica.DevOps.K8S.Providers.InCluster;
using Monica.DevOps.K8S.Providers.SshRemoteKubectl;
using Monica.DevOps.K8S.Services;
using Monica.DevOps.K8S.Services.Support;
using Monica.DevOps.Localization;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public class ModuleK8S : MonicaModule<ModuleK8SOption>
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(K8SPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(K8SPermissions.View, PermissionTraits.Sensitive | PermissionTraits.HostControl);
                permissions.Write(K8SPermissions.ManageConfig, PermissionTraits.HostControl);
                permissions.Execute(K8SPermissions.Operate, PermissionTraits.Destructive | PermissionTraits.HostControl);
            }, typeof(ModuleK8S)));
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<K8SResource>());
    }

    public override void ConfigureServices(ModuleContext<ModuleK8SOption> context)
    {
        var services = context.Services;
        services.AddSingleton<IK8SRuntimeConfigStore, K8SRuntimeConfigStore>();
        services.AddScoped<IK8SProvider, SshRemoteKubectlProvider>();
        services.AddScoped<K8SMessageLocalizer>();
        services.AddScoped<K8SResourceDiscoveryService>();
        services.AddScoped<K8SClusterService>();
        services.AddScoped<K8SRestartService>();
        services.AddScoped<K8SScaleService>();
        services.AddScoped<K8SFacade>();

        if (Option.NodePortAddresses.Enabled)
        {
            services.AddSingleton<IK8SInClusterServiceReader, K8SInClusterServiceReader>();
            services.AddSingleton<K8SNodePortAddressResolver>();
            services.AddHostedService<K8SNodePortAddressInitializer>();
        }
    }
}

public static class ModuleK8SBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers Kubernetes operations, including localized operation results.
        /// </summary>
        public ModuleRegistration<ModuleK8S, ModuleK8SOption> AddK8S(Action<ModuleK8SOption>? action = null)
        {
            return builder.AddModule<ModuleK8S, ModuleK8SOption>(action);
        }
    }
}

public class ModuleK8SOption : ModuleOptions<ModuleK8S>
{
    /// <summary>
    /// Gets or sets optional in-cluster NodePort address publication. Disabled by default; when enabled,
    /// one attempt runs in the background without delaying host startup. Addresses published after initial
    /// registration are collected by service discovery on a subsequent heartbeat when configured as metadata.
    /// </summary>
    public K8SNodePortAddressOptions NodePortAddresses { get; set; } = new();

    public K8SRuntimeConfig RuntimeConfig { get; set; } = new();

    public int SshPort { get; set; } = 22;

    public int CommandTimeoutSeconds { get; set; } = 30;

    public string KubectlCommand { get; set; } = "kubectl";
}
