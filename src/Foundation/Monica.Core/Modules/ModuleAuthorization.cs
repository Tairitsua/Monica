using Monica.Core.Execution.Facades;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Exceptions;
using Monica.Core.Authorization.Models;
using Monica.Core.Execution;
using Monica.Core.Execution.Mvc;
using Monica.Core.Identity;
using Monica.Core.Localization;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;

namespace Monica.Modules;

/// <summary>Registers the host's native authorization policies and Monica permission rules.</summary>
public static class ModuleAuthorizationBuilderExtensions
{
    /// <summary>Composes authorization independently of authentication. Unconfigured permissions are denied in every environment.</summary>
    public static ModuleRegistration<ModuleAuthorization, ModuleAuthorizationOption> AddAuthorization(
        this IMonicaBuilder builder, Action<ModuleAuthorizationOption>? configure = null)
        => builder.AddModule<ModuleAuthorization, ModuleAuthorizationOption>(configure);
}

/// <summary>Compiles permissions for HTTP and non-HTTP execution. Authentication and CORS order themselves before this module.</summary>
public class ModuleAuthorization : MonicaModule<ModuleAuthorizationOption>, IWebModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleLocalization, ModuleLocalizationOption>(options => options.AddResource<AuthorizationResource>());
        module.Require<ModuleExceptionHandling, ModuleExceptionHandlingOption>(
            options => options.AddExceptionMapper<AuthorizationExceptionMapper>());
        module.Require<ModuleExecutionPipeline, ModuleExecutionPipelineOption>(options =>
            options.AddBehavior(typeof(ExecutionAuthorizationBehavior<,>), ExecutionBehaviorOrder.Authorization,
                descriptor => descriptor.Point != MvcExecutionPoints.Action &&
                              ExecutionAuthorizationMetadata.RequiresAuthorization(descriptor)));
    }

    public override void ConfigureServices(ModuleContext<ModuleAuthorizationOption> context)
    {
        var services = context.Services;
        services.AddCallerIdentity();
        services.TryAddScoped<ExecutionPipelineCatalogFacade>();
        // MVC may already have installed the platform default. Preserve any host implementation.
        var existing = services.LastOrDefault(s => s.ServiceType == typeof(IAuthorizationMiddlewareResultHandler) && !s.IsKeyedService);
        if (existing?.ImplementationType == typeof(AuthorizationMiddlewareResultHandler)) services.Remove(existing);
        services.TryAddSingleton<IAuthorizationMiddlewareResultHandler, MonicaAuthorizationMiddlewareResultHandler>();
        services.AddAuthorization();
        services.AddSingleton<PermissionPolicyCompiler>();
        services.AddSingleton<IPostConfigureOptions<AuthorizationOptions>>(sp => sp.GetRequiredService<PermissionPolicyCompiler>());
        services.AddSingleton(sp =>
        {
            _ = sp.GetRequiredService<IOptions<AuthorizationOptions>>().Value;
            return sp.GetRequiredService<PermissionPolicyCompiler>().Catalog;
        });
        services.TryAddScoped<IPermissionAuthorizer, PermissionAuthorizer>();
        // Inspect active implementations, including jobs, event consumers and mediator handlers.
        Type[] executionTypes = [];
        context.Composition.OnServicesFinalized(static _ => { }, descriptors =>
            executionTypes = descriptors.Select(descriptor => descriptor.IsKeyedService
                    ? descriptor.KeyedImplementationType ?? descriptor.KeyedImplementationInstance?.GetType() ?? descriptor.ServiceType
                    : descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType() ?? descriptor.ServiceType)
                .Where(type => type.IsClass && !type.IsAbstract)
                .Distinct().ToArray());
        services.AddSingleton<PermissionStartupValidator>();
        services.AddHostedService(sp =>
        {
            var validator = sp.GetRequiredService<PermissionStartupValidator>();
            validator.ExecutionTypes = executionTypes;
            return validator;
        });
        context.Composition.AdmitHostedLifecycle(services[^1], typeof(PermissionStartupValidator));
    }

    public override void ConfigureApplicationBuilder(WebModuleContext<ModuleAuthorizationOption> context)
    {
        var app = context.ApplicationBuilder;
        app.ApplicationServices.GetRequiredService<PermissionStartupValidator>().Routes = app as IEndpointRouteBuilder;
        app.UseAuthorization();
    }

    protected override ModuleWebStage GetApplicationBuilderStage() => ModuleWebStage.AfterRouting;
}

/// <summary>Composition-time declarations and host rules. An explicit denial always wins, otherwise the most specific rule wins.</summary>
public class ModuleAuthorizationOption : ModuleOptions<ModuleAuthorization>
{
    /// <summary>Declares diagnostics for the pipeline required by authorization itself.</summary>
    public ModuleAuthorizationOption()
    {
        AddPermissions(ExecutionPipelinePermissions.Group, PermissionScope.Operational,
            p => p.Read(ExecutionPipelinePermissions.View, PermissionTraits.Sensitive), typeof(ModuleExecutionPipeline));
    }

    internal List<PermissionDefinition> Definitions { get; } = [];
    internal List<PermissionRule> Rules { get; } = [];

    /// <summary>Declares a module group. Names are global and case-insensitive. Declarations grant no access.</summary>
    public void AddPermissions(string group, PermissionScope scope, Action<PermissionGroupBuilder> configure,
        Type? ownerModuleType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        var builder = new PermissionGroupBuilder();
        configure(builder);
        Definitions.AddRange(builder.Entries.Select(p => p.Build(group, scope, ownerModuleType)));
    }

    /// <summary>Selects exact permission names at the highest specificity.</summary>
    public PermissionSelector For(params string[] permissions)
    {
        if (permissions.Length == 0 || permissions.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Supply at least one non-blank permission name.", nameof(permissions));
        var names = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(this, 4, $"For({string.Join(", ", names)})", p => names.Contains(p.Name));
    }

    /// <summary>Selects a group ahead of all scope rules.</summary>
    public PermissionSelector ForGroup(string group)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        return new(this, 3, $"ForGroup({group})", p => group.Equals(p.Group, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Selects operational permissions, optionally filtered with Where.</summary>
    public PermissionScopeSelector ForOperational() => new(this, PermissionScope.Operational);

    /// <summary>Selects application permissions, optionally filtered with Where.</summary>
    public PermissionScopeSelector ForApplication() => new(this, PermissionScope.Application);
}
