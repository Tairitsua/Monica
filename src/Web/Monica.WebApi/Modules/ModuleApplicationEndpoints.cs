using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core;
using Monica.Core.ApplicationRoles;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.Results;
using Monica.WebApi.ApplicationEndpoints;

namespace Monica.Modules;

/// <summary>Maps locally implemented application operations using ASP.NET Core Minimal APIs.</summary>
public sealed class ModuleApplicationEndpoints : MonicaModule<ModuleApplicationEndpointsOption>, IWebHostRequiredModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleApplication>();
        module.Require<ModuleApplicationModel>();
        module.Require<ModuleExceptionHandling>();
    }

    /// <inheritdoc />
    protected override ModuleWebStage GetApplicationBuilderStage() => ModuleWebStage.AfterRoutingAdmission;

    /// <inheritdoc />
    public override void ConfigureApplicationBuilder(WebModuleContext<ModuleApplicationEndpointsOption> context)
    {
        var services = context.ApplicationBuilder.ApplicationServices;
        var model = services.GetRequiredService<IApplicationModel>();
        var health = services.GetRequiredService<IRoleHealthStateProvider>();
        context.ApplicationBuilder.Use((http, next) => ApplicationEndpointAdmission.InvokeAsync(http, next, model, health));
    }

    /// <inheritdoc />
    public override void ConfigureEndpoints(WebModuleContext<ModuleApplicationEndpointsOption> context)
    {
        var app = context.RequireWebApplication();
        var model = app.Services.GetRequiredService<IApplicationModel>();
        var json = app.Services.GetRequiredService<IJsonSerializerOptionsProvider>();
        foreach (var operation in model.Operations.Values)
        {
            if (operation.Binding is not { } executor) continue;
            foreach (var binding in operation.HttpBindings)
                Map(operation, binding, executor);
        }

        void Map(ApplicationOperationDefinition operation, OperationHttpBinding binding, IOperationExecutionBinding executor)
        {
            var plan = new ApplicationEndpointPlan(operation, binding, executor, json.SerializerOptions);
            Func<HttpContext, Task> handler = plan.InvokeAsync;
            var endpoint = app.MapMethods(binding.Route, [binding.Method], handler)
                .WithName(binding.TransportBindingId)
                .WithDisplayName($"{binding.Method} {binding.Route} ({operation.OperationId})")
                .WithApplicationOperation(operation, binding)
                .WithMetadata(plan)
                // Business policy is evaluated once by the operation execution pipeline.
                .WithMetadata(plan.DeclarationMetadata.Where(attribute => attribute is not IAuthorizeData).ToArray())
                .Produces<Result>(StatusCodes.Status400BadRequest);

            if (binding == operation.InternalRpcBinding || !model.IsRoleActive(operation.RoleId))
                endpoint.ExcludeFromDescription();

            if (!plan.DeclarationMetadata.OfType<Microsoft.AspNetCore.Http.Metadata.ITagsMetadata>().Any())
                endpoint.WithTags(operation.RoleId);
        }
    }
}

/// <summary>Configures application endpoint transport composition.</summary>
public sealed class ModuleApplicationEndpointsOption : ModuleOptions<ModuleApplicationEndpoints>;

/// <summary>Registers the application-operation HTTP receiver for a Monica web host.</summary>
public static class ModuleApplicationEndpointsBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>Maps operations with local implementations and installs post-routing, pre-binding admission.</summary>
        /// <remarks>Configure the application deployment before starting the host. Internal receivers need a host admission policy.</remarks>
        public ModuleRegistration<ModuleApplicationEndpoints, ModuleApplicationEndpointsOption> AddApplicationEndpoints() =>
            builder.AddModule<ModuleApplicationEndpoints, ModuleApplicationEndpointsOption>();
    }
}
