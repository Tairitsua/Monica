using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.DevOps.FileOps.Abstractions;
using Monica.DevOps.FileOps.Facades;
using Monica.DevOps.Localization;
using Monica.DevOps.FileOps.Models;
using Monica.DevOps.FileOps.Services;
using Monica.DevOps.FileOps.Services.Support;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public class ModuleFileOps : MonicaModule<ModuleFileOpsOption>
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(FileOpsPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(FileOpsPermissions.View, PermissionTraits.Sensitive | PermissionTraits.HostControl);
                permissions.Read(FileOpsPermissions.Download, PermissionTraits.Sensitive | PermissionTraits.HostControl);
                permissions.Write(FileOpsPermissions.Write, PermissionTraits.HostControl);
                permissions.Write(FileOpsPermissions.Delete, PermissionTraits.Destructive | PermissionTraits.HostControl);
                permissions.Write(FileOpsPermissions.ManagePolicy, PermissionTraits.HostControl);
            }, typeof(ModuleFileOps)));
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<FileOpsResource>());
    }

    public override void ConfigureServices(ModuleContext<ModuleFileOpsOption> context)
    {
        var services = context.Services;
        services.AddSingleton<IFileOpsRuntimeConfigStore, FileOpsRuntimeConfigStore>();
        services.AddSingleton<FileOpsPathPolicy>();
        services.AddSingleton<FileOpsTextInspector>();
        services.AddScoped<FileOpsMessageLocalizer>();
        services.AddScoped<FileOpsWorkspaceService>();
        services.AddScoped<FileOpsTransferService>();
        services.AddScoped<IFileOpsWorkspaceService>(provider => provider.GetRequiredService<FileOpsWorkspaceService>());
        services.AddScoped<IFileOpsTransferService>(provider => provider.GetRequiredService<FileOpsTransferService>());
        services.AddScoped<FileOpsFacade>();
    }
}

public static class ModuleFileOpsBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the FileOps runtime, including localized operation results.
        /// </summary>
        public ModuleRegistration<ModuleFileOps, ModuleFileOpsOption> AddFileOps(Action<ModuleFileOpsOption>? action = null)
        {
            return builder.AddModule<ModuleFileOps, ModuleFileOpsOption>(action);
        }
    }
}

public class ModuleFileOpsOption : ModuleOptions<ModuleFileOps>
{
    public FileOpsRuntimeConfig RuntimeConfig { get; set; } = new();
}
