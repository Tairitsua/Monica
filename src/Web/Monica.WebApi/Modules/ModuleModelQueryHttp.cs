using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Monica.Core;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.ModelQuery.Abstractions;

namespace Monica.Modules;

/// <summary>Registers Web API access to host model query metadata.</summary>
public static class ModuleModelQueryHttpBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>Exposes model query snapshots on the optional operational status endpoint.</summary>
        public ModuleRegistration<ModuleModelQueryHttp, ModuleModelQueryHttpOption> AddModelQueryHttp(
            Action<ModuleModelQueryHttpOption>? configure = null)
            => builder.AddModule<ModuleModelQueryHttp, ModuleModelQueryHttpOption>(configure);
    }
}

/// <summary>Publishes the model query metadata endpoint protected by <see cref="ModelQueryPermissions.View"/>.</summary>
public sealed class ModuleModelQueryHttp : MonicaModule<ModuleModelQueryHttpOption>, IWebModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleModelQuery>();
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(ModelQueryPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(ModelQueryPermissions.View, PermissionTraits.Sensitive);
            }, typeof(ModuleModelQueryHttp)));
    }

    public override void ConfigureEndpoints(WebModuleContext<ModuleModelQueryHttpOption> context)
    {
        UseEndpoints(context, endpoints =>
        {
            var tagName = Option.GetStatusApiGroup();

            endpoints.MapGet("/model-query/status", async (
                HttpResponse response,
                IModelQuerySnapshotFactory factory,
                string? modelName = null) =>
            {
                var snapshots = factory.GetSnapshots();
                if (modelName is not null)
                {
                    var requestedName = modelName.Trim();
                    snapshots = snapshots.Where(p => string.Equals(p.Model.Name, requestedName, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                var res = new
                {
                    count = snapshots.Count,
                    models = snapshots.Select(p => p.Model.Name),
                    snapshots = snapshots.Select(x => new
                    {
                        x.Model,
                        x.Fields
                    })
                };
                await response.WriteAsJsonAsync(res);
            })
            .RequirePermission(ModelQueryPermissions.View)
            .WithName("GetModelQueryStatus")
            .WithTags(tagName)
            .WithSummary("Gets ModelQuery status")
            .WithDescription("Returns the model snapshots owned by this Monica host.");
        });
    }

}

/// <summary>Controls the operational ModelQuery endpoint.</summary>
public sealed class ModuleModelQueryHttpOption : MinimalApiModuleOptions<ModuleModelQueryHttp>
{
    internal string GetStatusApiGroup() => ApiGroup ?? ModuleSystem.DefaultApiGroupName ?? nameof(ModuleModelQuery);
}
