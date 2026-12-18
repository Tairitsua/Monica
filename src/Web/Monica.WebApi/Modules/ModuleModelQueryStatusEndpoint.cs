using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.ModelQuery.Abstractions;

namespace Monica.Modules;

/// <summary>Selects HTTP access to model metadata on a ModelQuery registration.</summary>
public static class ModuleModelQueryStatusEndpointRegistrationExtensions
{
    /// <summary>
    /// Publishes <c>GET /model-query/status</c> on an ASP.NET Core host.
    /// This endpoint is absent by default and requires <see cref="ModelQueryPermissions.View"/>.
    /// </summary>
    /// <returns>The original ModelQuery registration for further configuration.</returns>
    public static ModuleRegistration<ModuleModelQuery, ModuleModelQueryOption> UseStatusEndpoint(
        this ModuleRegistration<ModuleModelQuery, ModuleModelQueryOption> module) =>
        module.Include<ModuleModelQueryStatusEndpoint, ModuleModelQueryStatusEndpointOption>(static _ => { });
}

/// <summary>Publishes the model query metadata endpoint protected by <see cref="ModelQueryPermissions.View"/>.</summary>
public sealed class ModuleModelQueryStatusEndpoint : MonicaModule<ModuleModelQueryStatusEndpointOption>, IWebHostRequiredModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleModelQuery>();
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(ModelQueryPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(ModelQueryPermissions.View, PermissionTraits.Sensitive);
            }, typeof(ModuleModelQueryStatusEndpoint)));
    }

    public override void ConfigureEndpoints(WebModuleContext<ModuleModelQueryStatusEndpointOption> context)
    {
        UseEndpoints(context, endpoints =>
        {
            var tagName = Application.ModuleSystem.DefaultApiGroupName ?? nameof(ModuleModelQuery);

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
public sealed class ModuleModelQueryStatusEndpointOption : ModuleOptions<ModuleModelQueryStatusEndpoint>;
